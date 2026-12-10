"""Freeze scheduled signals, diagnostics and executions with the pinned Python simulator."""

import argparse
from copy import deepcopy
from hashlib import sha256 as sha256_bytes
import json
from pathlib import Path
import tempfile

import grid_oracle
from history_fixture import oracle
from money_replay import ArchiveEvidenceError, historical as normalize_history, scenario, START
from partial_replay import configure as configure_partial, prepare as prepare_partial
from s01_replay import MINUTE, ORACLE_SHA, epoch, read_json, sha256, use_oracle, write_json
from series_replay import argument, bars_json
from signal_replay import configure_actions, prepare as prepare_actions


MODES = {"UnionCloses": "union_closes", "PerGroup": "per_group", "LegacyTriggerOnly": "legacy_trigger_only"}
OPS = {"LessThan": "lt", "GreaterThan": "gt", "CrossUp": "cross_up", "CrossDown": "cross_down"}
STAGES = ("Entry", "Exit", "Add", "Stop")
BASELINE = {
    "union": ((908, 1147, 2233, 862), 37, 0, 10),
    "per-group": ((525, 581, 1042, 282), 31, 1, 8),
    "legacy": ((187, 1147, 2233, 862), 35, 0, 9),
}


def candle(tf=1, field="Close", shift=0):
    return dict(spec=dict(kind="Candle", intervalMinutes=tf, field=field), shift=shift)


def indicator(kind, tf, period, shift=0):
    return dict(spec=dict(kind=kind, intervalMinutes=tf, period=period), shift=shift)


def num(value):
    return dict(spec=dict(kind="Constant", constant=value), shift=0)


def cond(op, left, right):
    return dict(operator=op, left=left, right=right)


def argument_closes():
    return dict(mode="ArgumentCloses")


def fixed(*intervals):
    return dict(mode="FixedCloses", intervals=list(intervals))


def rules(*groups, clocks=None):
    value = dict(groups=list(groups))
    if clocks is not None:
        value["clocks"] = clocks
    return value


def stage_argument(item):
    result = argument(item["spec"])
    if item["shift"]:
        result["shift"] = item["shift"]
    return result


def strategy_config(value):
    strategy = dict(evaluation_schedule=MODES[value["mode"]])
    schedules = {}
    for stage in STAGES:
        name = stage.lower()
        if name not in value:
            continue
        rule = value[name]
        strategy[name + "_groups"] = [
            [dict(left=stage_argument(f["left"]), operator=OPS[f["operator"]], right=stage_argument(f["right"]))
             for f in group] for group in rule["groups"]]
        if "clocks" in rule:
            schedules[name] = [
                dict(mode="argument_closes") if spec["mode"] == "ArgumentCloses"
                else dict(mode="fixed_closes", intervals=spec["intervals"]) for spec in rule["clocks"]]
    if schedules:
        strategy["group_schedules"] = schedules
    return strategy


def decode(value):
    from simulator.signals import ClosedSeries

    def rows(values):
        return [[item["prices"]["startMs"], *(float(item["prices"][key]) for key in ("open", "high", "low", "close")),
                 float(item["volume"]), float(item["turnover"])] for item in values]
    replay = value["replay"]
    prepared, _ = prepare_partial(replay) if replay["options"]["exit"] == "partial" else prepare_actions(replay)
    data, _, engine, start, end, full = prepared
    if value["strategy"].get("legacyAddUsesExitSignals"):
        engine["add"] = engine["exit"]
    config = dict(period=dict(start_ms=start, end_ms=end),
                  strategy=strategy_config(value["strategy"]), engine=engine,
                  execution=dict(veles_calculation="Full Candle" if full else "Candle",
                                 allow_entry_on_exit_bar=engine["allow_entry_on_exit_bar"],
                                 legacy_trigger_tf=value["strategy"].get("legacyTriggerMinutes")),
                  service_fee_model=dict(monthly_cap_usdt=0, positive_gross_share=0))
    return dict(rows=rows(value["rows"]), warm={int(tf): rows(bars) for tf, bars in value["warm"].items()},
                config=config, prepared=prepared, source_type=ClosedSeries,
                override=MODES[value["entryOverride"]] if value.get("entryOverride") else None)


class CollectedSchedule(Exception):
    pass


def stages_for(config):
    strategy = config["strategy"]
    active = ["Entry"]
    if config["engine"]["exit"] != "partial":
        active.append("Exit")
    active.extend(stage for stage in ("Add", "Stop") if stage.lower()+"_groups" in strategy)
    return active


def collect_calls(config, override):
    from simulator.run import replay_prepared

    class Capture:
        def __init__(self):
            self.calls = []

        def signal_events(self, groups, start, end, schedule, *, legacy_tf=None, group_schedules=None, coverage=None):
            self.calls.append((groups, start, end, schedule, legacy_tf, group_schedules))
            return set()

        @property
        def execution_data(self):
            raise CollectedSchedule

    captured = Capture()
    try:
        replay_prepared(config, captured, schedule=override)
    except CollectedSchedule:
        return dict(zip(stages_for(config), captured.calls, strict=True))
    raise RuntimeError("Python dispatch did not reach execution")


def direct_schedule(calls, source):
    from simulator.signals import signal_events

    result = {}
    for stage, args in calls.items():
        coverage = {}
        events = signal_events(args[0], source, *args[1:], coverage=coverage)
        result[stage] = dict(events=sorted(events), coverage=coverage)
    return result


def split_diagnostic(raw, strategy, stage):
    rule = strategy[stage.lower()]
    groups = []
    for group, original in zip(raw["groups"], rule["groups"], strict=True):
        filters = []

        def projection(key, operand):
            item = row.get(key)
            return (dict(argument=operand, value=item["value"],
                         candleCloseMs=epoch(item["candle_close_utc"]) if item["candle_close_utc"] else None)
                    if item else None)

        for row, condition in zip(group["filters"], original, strict=True):
            left, right = condition["left"], condition["right"]
            filters.append(dict(left=projection("left", left), right=projection("right", right),
                                operator=condition["operator"], matched=row["matched"],
                                previousLeft=projection("previous_left", left),
                                previousRight=projection("previous_right", right)))
        groups.append(dict(group=group["group"], intervals=group["intervals_minutes"],
                           checkedAtMs=epoch(group["checked_at_utc"]) if group["checked_at_utc"] else None,
                           checkedAtEvent=group["checked_at_event"], matched=group["matched"], filters=filters))
    return dict(mode={mode: key for key, mode in MODES.items()}[raw["schedule"]], groups=groups)


def expected(value, simulate):
    from simulator.run import PreparedReplay, replay_prepared
    from simulator.signals import describe_signal_checks

    prepared = decode(value)
    config, override = prepared["config"], prepared["override"]
    source = prepared["source_type"](prepared["rows"], prepared["warm"])
    data, _, engine, start, end, full = prepared["prepared"]
    extra = len(prepared["rows"]) - len(data[0])
    marks = [row[:5] for row in prepared["rows"][:extra]] + data[1]

    class Observed(PreparedReplay):
        def __init__(self):
            super().__init__(source, marks, data[2], data[3])
            self.events = []
            self.calls = []

        def signal_events(self, groups, begin, until, schedule, *, legacy_tf=None, group_schedules=None, coverage=None):
            events = super().signal_events(groups, begin, until, schedule, legacy_tf=legacy_tf,
                                           group_schedules=group_schedules, coverage=coverage)
            self.calls.append((groups, begin, until, schedule, legacy_tf, group_schedules))
            self.events.append(dict(events=sorted(events), coverage=coverage.copy()))
            return events

    runner = Observed()
    result, trades, _, entries = replay_prepared(config, runner, schedule=override, diagnose_at=end)
    stages = stages_for(config)
    schedule = dict(zip(stages, runner.events, strict=True))
    calls = collect_calls(config, override)
    if list(calls.values()) != runner.calls or direct_schedule(calls, source) != schedule:
        raise ValueError("Scheduled events differ from replay_prepared")
    diagnostics = []
    for time in value["diagnoseAt"]:
        items = {}
        for stage, (groups, begin, until, mode, legacy, group_schedules) in calls.items():
            raw = describe_signal_checks(groups, source, begin, until, time, mode,
                                         legacy_tf=legacy, group_schedules=group_schedules)
            if time == end and raw != result["diagnostic"]["signal_checks"][stage.lower()]:
                raise ValueError(f"{stage} diagnostic differs from replay_prepared")
            items[stage] = split_diagnostic(raw, value["strategy"], stage)
        diagnostics.append(dict(timeMs=time, stages=items))

    actions = {stage.lower() + "s": set(schedule[stage]["events"]) if stage in schedule else set()
               for stage in ("Exit", "Add", "Stop")}
    if "Add" not in schedule and engine.get("add") == engine["exit"]:
        actions["adds"] = actions["exits"]
    traced_options = dict(engine)
    if override == "legacy_trigger_only":
        traced_options["allow_entry_on_exit_bar"] = True
    journal = grid_oracle.expected((data, set(entries), traced_options, start, end, full), simulate, actions)
    series = journal["series"]
    if ([(row["reason"], row["exitMs"], row["quantity"]) for row in series["trades"]]
            != [(row["exit_reason"], epoch(row["exit_utc"]), row["quantity"]) for row in trades]
            or series["totalNet"] != result["total_net"] or series["funding"] != result["funding"]):
        raise ValueError("Traced execution differs from replay_prepared")
    return dict(schedule=schedule, diagnostics=diagnostics, replay=journal)


def synthetic():
    above = cond("GreaterThan", candle(), num(50))
    below = cond("LessThan", candle(), num(50))
    always = cond("GreaterThan", num(2), num(1))
    never = cond("LessThan", num(2), num(1))
    cross = cond("CrossUp", candle(), num(100))
    skew = cond("CrossDown", candle(1, shift=1), candle(2, "Open"))

    def sample(bars, entry, *, mode="UnionCloses", exit=None, add=None, stop=None, prior=False,
               legacy=None, override=None, partial=False, **settings):
        raw = scenario(bars, [101] * len(bars), [], takeProfit=.05, budget=200, leverage=1)
        configure_actions(raw, signal_stop=stop is not None, **settings)
        if partial:
            configure_partial(raw, ((.01, .5), (.08, .5)))
        rule = dict(mode=mode, entry=entry)
        if not partial:
            rule["exit"] = exit or rules([below])
        if add is not None:
            rule["add"] = add
        if stop is not None:
            rule["stop"] = stop
        if legacy:
            rule["legacyTriggerMinutes"] = legacy
        rows = [bar + [1, bar[4]] for bar in raw["trade"]]
        if prior:
            rows.insert(0, [START-MINUTE, 100, 100, 100, 100, 1, 100])
        return dict(replay=raw, rows=bars_json(rows), warm={}, strategy=rule, entryOverride=override,
                    diagnoseAt=list(dict.fromkeys((START+1, START+MINUTE, raw["endMs"]-1, raw["endMs"]))))

    yield "mixed-cross-and-shift", sample([100, 100, 102, 103, 99, 98, 102, 101],
                                        rules([cross, above], [skew], [cross]), signal_take=True)
    yield "three-valued-groups", sample([100, 100, 100, 100],
        rules([cond("GreaterThan", indicator("ExponentialMovingAverage", 1, 8), num(0)), never],
              [cond("GreaterThan", indicator("ExponentialMovingAverage", 1, 8), num(0))], [always]))
    yield "constant-clockless", sample([100, 100, 100], rules([always]))
    slow = sample([100, 100, 100, 101, 101, 102, 103, 103, 104],
        rules([cond("CrossUp", candle(3), num(100))], clocks=[fixed(1)]), mode="PerGroup",
        exit=rules([never], clocks=[fixed(1)]))
    delta = -slow["replay"]["startMs"] % (3 * MINUTE)
    for key in ("startMs", "endMs"):
        slow["replay"][key] += delta
    for key in ("trade", "mark"):
        for bar in slow["replay"][key]:
            bar[0] += delta
    for row in slow["rows"]:
        row["prices"]["startMs"] += delta
    slow["diagnoseAt"] = [time + delta for time in slow["diagnoseAt"]]
    yield "faster-clock-keeps-one-slow-cross", slow
    yield "separate-clocks", sample([100, 100, 102, 103, 101, 98, 99, 105, 99],
        rules([cross], [above], clocks=[fixed(1, 3), fixed(3)]), mode="PerGroup",
        exit=rules([above], clocks=[fixed(2)]), add=rules([above], clocks=[fixed(3)]),
        stop=rules([cond("CrossDown", candle(), num(101))], clocks=[argument_closes()]),
        offsets=(0,.01), weights=(1,1), signal_take=True, gate=.03)
    yield "per-group-legacy-override", sample([100, 100, 106, 100, 100, 106, 100, 107, 100],
        rules([above], clocks=[fixed(1)]), mode="PerGroup", legacy=3, override="LegacyTriggerOnly",
        exit=rules([above], clocks=[fixed(2)]), add=rules([above], clocks=[fixed(3)]))
    yield "configured-legacy", sample([100, 106, 100, 106, 100, 106, 100, 106, 100],
        rules([above]), mode="LegacyTriggerOnly", legacy=2, prior=True)
    for name, changes in (("market-open-boundary", {}), ("limit-open-boundary", dict(first=.01)),
                          ("candle-open-boundary", dict(full=False)), ("last-close-next-open", dict(signal_take=True)),
                          ("last-close-no-next-open", dict(next_open=False))):
        yield name, sample([100, 101, 100, 102], rules([above]), prior=True, exit=rules([above]), **changes)
    yield "partial-with-stop", sample([100, 100, 102, 99, 98], rules([above]), partial=True,
                                      stop=rules([cond("LessThan", candle(), num(100))]))
    yield "last-boundary-entry-deferred", sample([100, 101, 100, 105],
        rules([cond("GreaterThan", candle(), num(104))]), prior=True)
    legacy_fallback = sample([100, 95, 95], rules([cond("GreaterThan", candle(), num(98))]),
                             exit=rules([cond("LessThan", candle(), num(98))]), next_open=False,
                             offsets=(0,.02), weights=(1,1), signal_take=True, gate=.5)
    legacy_fallback["strategy"]["legacyAddUsesExitSignals"] = True
    yield "legacy-exit-drives-add-without-separate-groups", legacy_fallback
    with_add = deepcopy(legacy_fallback)
    with_add["strategy"]["add"] = rules([cond("LessThan", candle(), num(1))])
    yield "explicit-add-groups-override-legacy-fallback", with_add
    fixed_fallback = deepcopy(legacy_fallback)
    fixed_fallback["replay"]["options"].update(exit="fixed", signalTakeThreshold=None)
    yield "fixed-exit-drives-legacy-add", fixed_fallback
    yield "clock-does-not-close-at-end", sample([100, 100, 100, 100, 100, 100, 100], rules([above], clocks=[fixed(3)]),
        mode="PerGroup", exit=rules([above], clocks=[fixed(3)]))


def historical(data, archive):
    sources, normalized = normalize_history(data, archive)
    cfg = read_json(archive / "full.json")
    rows, _, _, _, warm, _ = data.load_data(cfg, archive)
    ema, rsi, mfi = "ExponentialMovingAverage", "RelativeStrengthIndex", "MoneyFlowIndex"
    stages = dict(entry=rules([cond("CrossUp",candle(),indicator(ema,1,8)),cond("GreaterThan",candle(1,"Volume"),num(5))],
                             [cond("LessThan",indicator(rsi,5,14),num(40)),cond("LessThan",candle(5),num(68))]),
                  exit=rules([cond("CrossDown",candle(),indicator(ema,1,8))],[cond("GreaterThan",indicator(mfi,5,10),num(68))]),
                  add=rules([cond("LessThan",candle(),indicator(ema,1,20,1))]),
                  stop=rules([cond("CrossDown",candle(),indicator(ema,5,5))],[cond("LessThan",indicator(rsi,15,12),num(33))]))
    clocks = dict(entry=[argument_closes(),fixed(5)],exit=[argument_closes(),fixed(5)],
                  add=[fixed(3,5)],stop=[argument_closes(),fixed(15)])
    cases = {}
    for name in BASELINE:
        replay = configure_actions(deepcopy(normalized["full"]), mode="SIGNAL", next_open=True,
                                   offsets=(0,.004,.009), weights=(1,1,2), signal_take=True, gate=.006,
                                   signal_stop=True, stop_gate=-.014, stop=.02, resting=2)
        replay["signals"] = []
        strategy = dict(deepcopy(stages), mode="PerGroup" if name == "per-group" else "UnionCloses")
        if name == "per-group":
            for stage, specs in clocks.items():
                strategy[stage]["clocks"] = specs
        if name == "legacy":
            strategy["legacyTriggerMinutes"] = 5
        start, end = replay["startMs"], replay["endMs"]
        cases[name] = dict(replay=replay, rows=bars_json(rows), warm={str(k):bars_json(v) for k,v in warm.items()},
                           strategy=strategy, entryOverride="LegacyTriggerOnly" if name=="legacy" else None,
                           diagnoseAt=[start+1, start+123*MINUTE+17, end-1, end])
    return sources, cases


SHARED_HISTORY = "history.json"
HISTORY_REPLAY_FIELDS = ("trade", "mark", "funding", "instrument")


def history_payload(case):
    return dict(rows=case["rows"], warm=case["warm"], replay={key: case["replay"][key] for key in HISTORY_REPLAY_FIELDS})


def read_archive_case(path):
    return next(read_archive_cases(path.parent, [path.name]))


def read_archive_cases(root, names):
    history = None
    for name in names:
        case = read_json(root / name)
        if "sharedHistory" in case:
            if case.pop("sharedHistory") != SHARED_HISTORY:
                raise ValueError(f"{name}: unknown shared schedule input")
            if history is None:
                manifest = read_json(root / "manifest.json")
                payload = (root / SHARED_HISTORY).read_bytes()
                if manifest["fixtureSha256"].get(SHARED_HISTORY) != sha256_bytes(payload).hexdigest():
                    raise ValueError(f"{SHARED_HISTORY}: SHA-256 mismatch")
                history = json.loads(payload)
            case.update(rows=history["rows"], warm=history["warm"])
            case["replay"].update(history["replay"])
        yield case


def generate(target, data, simulate, archive):
    target.mkdir(parents=True, exist_ok=True)
    hashes, sources = {}, {}
    if archive is None:
        path = target / "small.json"
        cases = [dict(name=name, input=value, expected=expected(value, simulate))
                 for name, value in synthetic()]
        path.write_text("[\n" + ",\n".join(json.dumps(case, allow_nan=False) for case in cases) + "\n]\n",
                        encoding="utf-8", newline="\n")
        hashes[path.name] = sha256(path)
    else:
        sources, cases = historical(data, archive)
        common = history_payload(cases["union"])
        shared = target / SHARED_HISTORY
        write_json(shared, common)
        hashes[SHARED_HISTORY] = sha256(shared)
        for label, value in cases.items():
            if history_payload(value) != common:
                raise ArchiveEvidenceError(f"UNVERIFIED: different historical input for {label}")
            reference = expected(value, simulate)
            series = reference["replay"]["series"]
            observed = (tuple(len(reference["schedule"][stage]["events"]) for stage in STAGES),
                        len(series["trades"]), int(series["position"] is not None), series["signalStopExits"])
            if observed != BASELINE[label] or len(series["minutes"]) != 3942 or len(value["replay"]["funding"]) != 9:
                raise ArchiveEvidenceError(f"UNVERIFIED: unexpected Python result for {label}: {observed}")
            reduced = {key: item for key, item in value.items() if key not in ("rows", "warm")}
            reduced["replay"] = {key: item for key, item in value["replay"].items() if key not in HISTORY_REPLAY_FIELDS}
            reduced["sharedHistory"] = SHARED_HISTORY
            for name, payload in ((label, reduced), (label+"-expected", reference)):
                path=target/(name+".json")
                write_json(path,payload)
                hashes[path.name]=sha256(path)
    write_json(target / "manifest.json", dict(pythonCommit=ORACLE_SHA, fixtureSha256=hashes, sources=sources))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--archive", type=Path)
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as checkout:
        try:
            path = Path(checkout)
            generate(args.out, oracle(path), use_oracle(path), args.archive.resolve() if args.archive else None)
        except ArchiveEvidenceError as error:
            raise SystemExit(str(error)) from error
        except FileNotFoundError as error:
            if args.archive is None:
                raise
            raise SystemExit(f"NEEDS_DATA: {Path(error.filename).name if error.filename else 'archive input'}") from error
        except (ValueError, OSError, ArithmeticError, TypeError, KeyError) as error:
            if args.archive is None:
                raise
            raise SystemExit(f"UNVERIFIED: {error}") from error
