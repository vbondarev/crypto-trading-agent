"""Freeze statistics, callbacks and artifact fields from the pinned Python simulator."""

import argparse
import csv
from copy import deepcopy
import hashlib
import io
import json
from pathlib import Path
import tempfile

from history_fixture import oracle
from money_replay import scenario, small as money_cases
from partial_replay import configure as partial, prepare as prepare_partial, synthetic as partial_cases
from s01_replay import MINUTE, ORACLE_SHA, epoch, read_json, sha256, write_json
from schedule_replay import decode, historical, prepare_actions
from signal_replay import START, configure_actions, synthetic as signal_cases


CASES = ("synchronized", "legacy-control")
LIMITATIONS = [
    "One-minute OHLC has no intrabar tick path, queue, partial fills or latency",
    "No account portfolio or Cross liquidation model",
    "Grid pull-up does not apply while holding a position; market first order has zero initial offset",
    "Closed-state synchronization is implemented; exact Veles numerical and execution parity is a separate validation",
]


def retime(value, beginning):
    delta = beginning - value["startMs"]
    value["startMs"] += delta
    value["endMs"] += delta
    value["signals"] = [t + delta for t in value["signals"]]
    value["funding"] = {str(int(key) + delta): rate for key, rate in value["funding"].items()}
    value["actions"] = {stage: [t + delta for t in stamps] for stage, stamps in value["actions"].items()}
    for key in ("trade", "mark"):
        for bar in value[key]:
            bar[0] += delta
    return value


def synthetic():
    for name in ("fundingTurnsProfitIntoLoss", "fundingMasksCostLoss", "reentry"):
        value = dict(money_cases())[name]
        configured = configure_actions(value, mode="SIMPLE", reentry=name == "reentry")
        yield name, configured, "truncate", False, 0
        if name == "fundingMasksCostLoss":
            yield "fundingMasksCostLoss-half-up", configured, "half_up", True, 0
    selected_actions = ("ordinary-gap-LONG-True", "ordinary-gap-LONG-False", "exit-next-open-LONG",
                        "retry-add", "rejected-next-open-mark", "cancel-pending-SHORT-False")
    for name, value in signal_cases():
        if name in selected_actions:
            yield name, value, "truncate", True, 0
    for name, value in partial_cases():
        if name in ("open-ledger", "custom-add-after-take", "short-two-opening-legs", "zero-take"):
            yield name, value, "half_up", True, 0
    prices = [100, 110, 100, 110, 100, 110, 100, 110, 100]
    monthly = configure_actions(scenario(prices, prices, (0, 2, 4, 6), budget=100, leverage=1,
                                         makerFee=0, takerFee=0, reinvest=0, takeProfit=.08), mode="SIMPLE")
    yield "month-cap", retime(monthly, epoch("2026-12-31T23:54:00+00:00")), "truncate", True, 1.2
    prices = [100, 100, 1e16, 100, 100]
    equity_units = configure_actions(scenario(prices, [100, 100, 1e16, 100, 99.99], [0, 3], budget=100, leverage=1,
        makerFee=0, takerFee=0, takeProfit=1e13, reinvest=0), mode="SIMPLE")
    yield "open-net-below-equity-precision", equity_units, "truncate", True, 0
    prices = [100, [110, 111, 87, 101], 99]
    marks = [100, [120, 122, 83, 106], 101]
    yield "open-equity-peak", configure_actions(scenario(prices, marks, [0], takeProfit=.9)), "truncate", True, 0
    prices = [100, [99.98, 99.98, 98.8, 99], [100.0001, 101, 100.0001, 100.0001]]
    short = configure_actions(scenario(prices, [100, 99, 101], [1], budget=100.85, leverage=1, slippage=.0001,
        rule=dict(quantityStep=.03, minimumQuantity=.03)), side="SHORT", next_open=False)
    yield "short-full-basis-at-break-even", partial(short, ((.01, .5), (.08, .5)), ("average", 0)), "truncate", True, 0
    no_trades = configure_actions(scenario([100, 100], [100, 100], [], takeProfit=.05), mode="SIMPLE")
    yield "empty", no_trades, "truncate", True, 0


class ExplicitSignals:
    trade_ticks = None

    def __init__(self, data, events):
        self.execution_data = data
        self.events = events

    def signal_events(self, groups, *_args, **_kwargs):
        return self.events[groups[0][0]]


def prepare(input_value, *, recompute_signals=False):
    from simulator.run import PreparedReplay
    from simulator.signals import signal_events

    class RecomputingReplay(PreparedReplay):
        def signal_events(self, groups, start, end, schedule, **kwargs):
            return signal_events(groups, self.source, start, end, schedule, **kwargs)

    if "scheduled" in input_value:
        decoded = decode(input_value["scheduled"])
        config = decoded["config"]
        config.update(deepcopy(input_value["reportConfig"]))
        data, _, _, _, _, _ = decoded["prepared"]
        extra = len(decoded["rows"]) - len(data[0])
        source = decoded["source_type"](decoded["rows"], decoded["warm"])
        marks = [row[:5] for row in decoded["rows"][:extra]] + data[1]
        item = data[3] | {"fundingInterval": input_value["fundingInterval"]}
        replay_type = RecomputingReplay if recompute_signals else PreparedReplay
        prepared = replay_type(source, marks, data[2], item)
        # Match the prepare-once, warmed-series contract of the benchmark.
        for key, groups in config["strategy"].items():
            if key.endswith("_groups"):
                for group in groups:
                    for filt in group:
                        for arg in (filt["left"], filt["right"]):
                            if arg["name"] != "Constant":
                                source.series(arg)
        return config, prepared, decoded["override"]

    value = input_value["raw"]
    prepared, actions = prepare_partial(value) if value["options"]["exit"] == "partial" else prepare_actions(value)
    data, events, cfg, start, end, full = prepared
    strategy = dict(evaluation_schedule="union_closes", entry_groups=[["entry"]])
    if cfg["exit"] != "partial":
        strategy["exit_groups"] = [["exit"]]
    if cfg["mode"] == "SIGNAL":
        strategy["add_groups"] = [["add"]]
    if cfg.get("signal_stop") is not None:
        strategy["stop_groups"] = [["stop"]]
    config = dict(period=dict(start_ms=start, end_ms=end), strategy=strategy, engine=cfg,
                  execution=dict(veles_calculation="Full Candle" if full else "Candle",
                                 allow_entry_on_exit_bar=cfg["allow_entry_on_exit_bar"]))
    config.update(deepcopy(input_value["reportConfig"]))
    item = data[3].copy()
    if input_value["fundingInterval"] is not None:
        item["fundingInterval"] = input_value["fundingInterval"]
    prepared = ExplicitSignals((*data[:3], item), dict(entry=events, add=actions["adds"], exit=actions["exits"], stop=actions["stops"]))
    return config, prepared, None


def replay(prepared, *, on_minute=None):
    from simulator.run import replay_prepared

    config, source, override = prepared
    result, trades, curve, events = replay_prepared(config, source, schedule=override, on_minute=on_minute)
    if isinstance(source, ExplicitSignals):
        result["signal_coverage"] = {}
    return result, trades, curve, events


def csv_rows(rows):
    handle = io.StringIO(newline="")
    if rows:
        writer = csv.DictWriter(handle, fieldnames=list(rows[0]))
        writer.writeheader()
        writer.writerows(rows)
    return handle.getvalue()


def encode(input_value, evidence, output):
    result, trades, curve, events = output
    name = input_value["name"]
    envelope = {key: value for key, value in evidence.items() if key not in ("comparison", "limitations")}
    envelope.update(results=[dict(result, name=name)], comparison=evidence["comparison"], limitations=evidence["limitations"])
    return {
        name + "-trades.csv": csv_rows(trades).encode("utf-8"),
        name + "-signals.json": json.dumps(sorted(events)).encode("utf-8"),
        name + "-equity.csv": csv_rows(curve).encode("utf-8"),
        "results.json": json.dumps(envelope, indent=2).encode("utf-8"),
    }


def evidence(prepared, sources):
    config, _, _ = prepared
    serialized = json.dumps(config, sort_keys=True).encode("utf-8")
    return dict(status="DRAFT / NO_TRADE_READY", config=config, config_sha256=hashlib.sha256(serialized).hexdigest(),
                source_sha256=source_hashes(),
                inputs_sha256={name: data["sha256"] for name, data in sources.items()}, comparison=None, limitations=LIMITATIONS)


def source_hashes():
    import simulator

    return {path.name: sha256(path) for path in sorted(Path(simulator.__file__).parent.glob("*.py"))}


def case(input_value, sources):
    prepared = prepare(input_value)
    metadata = evidence(prepared, sources)
    minutes = []
    output = replay(prepared, on_minute=lambda *value: minutes.append(value))
    artifacts = encode(input_value, metadata, output)
    return dict(input=input_value, expected={name: data.decode("utf-8") for name, data in artifacts.items()},
                engine=output[0]["config"], minuteCallback=minutes, evidence=metadata)


def reporter_options(rounding, basis, cap):
    options = dict(monthly_cap_usdt=cap, positive_gross_share=.1)
    reference = dict(closed_balance_rounding=rounding)
    return dict(service_fee_model=options, **(dict(reference=reference) if basis else {}))


SHARED_INPUTS = {
    label: "S02.05" for label in (
        "retry-add", "rejected-next-open-mark", "ordinary-gap-LONG-False", "ordinary-gap-LONG-True",
        "exit-next-open-LONG", "cancel-pending-SHORT-False",
    )
} | {label: "S02.06" for label in (
    "open-ledger", "short-two-opening-legs", "custom-add-after-take", "zero-take",
)}


def generate(root, data, archive):
    root.mkdir(parents=True, exist_ok=True)
    sources, files = {}, []
    if archive is None:
        cases = []
        for label, value, rounding, basis, cap in synthetic():
            result = case(dict(name="configured", raw=value, reportConfig=reporter_options(rounding, basis, cap),
                               fundingInterval=None), sources)
            result["label"] = label
            if label in SHARED_INPUTS:
                del result["input"]["raw"]
                result["input"]["rawRef"] = dict(stage=SHARED_INPUTS[label], name=label)
            cases.append(result)
        path = root / "small.json"
        path.write_text("[\n" + ",\n".join(json.dumps(item, allow_nan=False) for item in cases) + "\n]\n",
                        encoding="utf-8", newline="\n")
        files.append(path)
    else:
        sources, history = historical(data, archive)
        cfg = read_json(archive / "full.json")
        _, _, funding, instrument, _, _ = data.load_data(cfg, archive)
        for label, key in zip(CASES, ("union", "legacy"), strict=True):
            result = case(dict(name=label, scheduled=history[key], reportConfig=reporter_options("half_up", True, 1.2),
                               fundingInterval=int(instrument["fundingInterval"])), sources)
            projected = json.loads(result["expected"]["results.json"])["results"][0]
            if (len(result["minuteCallback"]), projected["closed"], projected["raw_entry_signals"], len(funding)) != (
                    3942, 37 if key == "union" else 35, 908 if key == "union" else 187, 9):
                raise ValueError(f"{label}: unexpected history control")
            path = root / (label + ".json")
            write_json(path, result)
            files.append(path)
    write_json(root / "manifest.json", dict(pythonCommit=ORACLE_SHA, sources=sources,
        fixtureSha256={path.name: sha256(path) for path in files}))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--archive", type=Path)
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as checkout:
        generate(args.out, oracle(Path(checkout)), args.archive)
