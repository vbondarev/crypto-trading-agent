"""Measure the grid, signal or partial-exit variants with the S01 worker protocol."""

import argparse
import json
from pathlib import Path
import platform
import subprocess
import sys
import tempfile
from time import perf_counter_ns

from grid_oracle import action_fields, close_summary, observe, prepare, replay
from money_benchmark import environment, legacy, measure_replay, summary as money_summary, verify_source_inventory
from money_replay import ArchiveEvidenceError, SIDES, verify_archive
from partial_replay import prepare as prepare_partial
from s01_benchmark import RESULT_PREFIX, Worker, milliseconds, verify
from s01_replay import epoch, extract_oracle, read_json, use_oracle, write_json
from signal_replay import prepare as prepare_signals
from tick_replay import ARCHIVE_BYTES, ARCHIVE_SHA, CONTROLS as TICK_CONTROLS, prepare as prepare_ticks


CASES = tuple(f"{mode}-{side}" for mode in ("full-custom", "candle-simple") for side in SIDES)
SIGNAL_CASES = tuple(f"next-{side}" for side in SIDES)
PARTIAL_CASES = tuple(f"be-open-{side}" for side in SIDES)
PARTIAL_REMAINDER = "be-close-LONG"
TICK_CASES = tuple(TICK_CONTROLS)


def summary(series):
    return dict(count=len(series["minutes"]), closed=len(series["trades"]), totalNet=series["totalNet"],
                funding=series["funding"], finalBudget=series["finalBudget"], fees=series["fees"],
                missed=series["missed"], cancellations=series["pullUpCancellations"],
                ambiguous=series["ambiguousLimitEntries"])


def verify_result(output, expected):
    result, trades, _, minutes = output
    verify(close_summary(output), summary(expected))
    if "deferredActions" in expected:
        actual = action_fields(result)
        verify(actual, {key: expected[key] for key in actual}, "signal actions")
    journal = [dict(entryMs=epoch(row["entry_utc"]), exitMs=epoch(row["exit_utc"]), reason=row["exit_reason"],
                    filledOrders=row["filled"], entryPrice=row["average_entry"], exitPrice=row["exit_price"],
                    quantity=row["quantity"], pricePnl=row["price_pnl"], fees=row["fees"],
                    net=row["net"], funding=row["funding"]) for row in trades]
    ref_journal = [{**{k: row[k] for k in ("entryMs", "exitMs", "reason", "filledOrders", "entryPrice",
                   "exitPrice", "quantity", "pricePnl", "net", "funding")},
                   "fees": row["entryFee"] + row["exitFee"]} for row in expected["trades"]]
    verify(journal, ref_journal, "trades")
    position = result["open_position"]
    ref_position = expected["position"]
    if position is None or ref_position is None:
        verify(position, ref_position, "position")
    else:
        verify(dict(entryMs=epoch(position["entry_utc"]), entryPrice=position["average_entry"],
                    quantity=position["quantity"], net=position["net"], filledOrders=position["filled"]),
               {k: ref_position[k] for k in ("entryMs", "entryPrice", "quantity", "net", "filledOrders")}, "position")
    if "partialTakeFills" in expected:
        verify_partial(result, trades, expected)
    keys = ("timeMs", "equity", "realized", "quantity", "markPrice")
    verify([dict(zip(keys, row)) for row in minutes],
           [{k: row[k] for k in keys} for row in expected["minutes"]], "minutes")


def verify_partial(result, trades, expected):
    counts = dict(partialTakeFills=result["partial_tp_fills"], rejectedTakeLevels=result["rejected_take_levels"],
                  breakEvenExits=result["break_even_exits"])
    verify(counts, {key: expected[key] for key in counts}, "partial counts")

    def check_legs(raw, reference):
        keys = ("reason", "price", "quantity", "funding", "net")
        actual = [{**{key: row[key] for key in keys}, "timeMs": epoch(row["utc"]), "cost": row["notional"],
                   "pricePnl": row["price_pnl"], "fees": row["fees"]} for row in raw]
        projected = [{**{key: row[key] for key in (*keys, "timeMs", "cost", "pricePnl")},
                      "fees": row["entryFee"] + row["exitFee"]} for row in reference]
        verify(actual, projected, "exit legs")

    for trade, reference in zip(trades, expected["trades"], strict=True):
        check_legs(trade["exit_fills"], reference["exitLegs"])
    if position := result["open_position"]:
        reference = expected["position"]
        open_fields = dict(realizedPartialNet=position["realized_partial_net"],
                           breakEvenPrice=position["break_even_price"], averagingCancelled=position["averaging_cancelled"],
                           remainingCost=position["average_entry"] * position["quantity"])
        verify(open_fields, {key: reference[key] for key in open_fields}, "partial open position")
        check_legs(position["exit_fills"], reference["exitLegs"])


def python_worker(checkout, root, case):
    simulate = use_oracle(checkout)
    path = root / (case + ".json")
    source = prepared = cold = None

    def prepare_source():
        if "tradeTickMinutes" in source:
            return prepare_ticks(source)
        if source["options"].get("partialExit") is not None:
            normalized, actions = prepare_partial(source)
        elif "actions" in source:
            normalized, actions = prepare_signals(source)
        else:
            normalized, actions = prepare(source), None
        return normalized, actions, None

    def run(value):
        prepared_input, actions, ticks = value
        return replay(prepared_input, simulate, actions, trade_ticks=ticks)

    def full():
        return run(prepare_source())

    for line in sys.stdin:
        request = json.loads(line)
        phase = request["phase"]
        if phase == "cold":
            source = read_json(path)
            prepared = prepare_source()
            cold = run(prepared)
            reply = dict(runtime=platform.python_version(), result=close_summary(cold))
        else:
            if source is None:
                source = read_json(path)
                prepared = prepare_source()
            if phase == "verify":
                reference = read_json(root / (case + "-expected.json"))
                for output in (cold if cold is not None else full(), run(prepared)):
                    verify_result(output, reference["series"])
                if source.get("tradeTickMinutes"):
                    normalized, actions, ticks = prepared
                    _, events, _, _ = observe(normalized, simulate, actions, trade_ticks=ticks)
                    expected = [event for event in reference["events"] if event["kind"] == "trade_tick_order"]
                    actual = [event for event in events if event["kind"] == "trade_tick_order"]
                    verify(actual, expected, "trade tick order")
                reply = dict(verified=True)
            else:
                operation = dict(prepare=prepare_source, replay=lambda: run(prepared), full=full)[phase]
                start = perf_counter_ns()
                for _ in range(request["iterations"]):
                    last = operation()
                reply = dict(elapsedMs=milliseconds(start, perf_counter_ns()))
                del last
        print(RESULT_PREFIX + json.dumps(reply), flush=True)


def previous_protocols(assembly, money):
    legacy(assembly)
    command = ["dotnet", str(assembly), "-method", "Simulator.Core.Tests.MoneyTimingTests.Measure"]
    for side in SIDES:
        reference = money_summary(read_json(money / f"full-{side}.json"))
        env = dict(environment(), SIMULATOR_MONEY_TIMING="1", SIMULATOR_MONEY_ARCHIVE=str(money),
                   SIMULATOR_MONEY_SIDE=side)
        with Worker(command, env) as child:
            verify(child.measure("cold")["result"], reference)
            if not child.measure("verify")["verified"]:
                raise ValueError(f"S02.03 verification failed for {side}")
        print(f"S02.03 protocol verified for {side}", flush=True)


def grid_protocols(assembly, root, cases=CASES, stage="S02.04"):
    command = ["dotnet", str(assembly), "-method", "Simulator.Core.Tests.GridTimingTests.Measure"]
    for case in cases:
        ref = summary(read_json(root / f"{case}-expected.json")["series"])
        env = dict(environment(), SIMULATOR_GRID_TIMING="1", SIMULATOR_GRID_ARCHIVE=str(root),
                   SIMULATOR_GRID_SCENARIO=case)
        with Worker(command, env) as child:
            verify(child.measure("cold")["result"], ref)
            if not child.measure("verify")["verified"]:
                raise ValueError(f"{stage} verification failed for {case}")
        print(f"{stage} protocol verified for {case}", flush=True)


def benchmark(root, assembly, output, cases=CASES):
    verify_remainder = cases == PARTIAL_CASES
    checked_cases = (*cases, PARTIAL_REMAINDER) if verify_remainder else cases
    required = [name + suffix for name in checked_cases for suffix in (".json", "-expected.json")]
    manifest = verify_archive(root, "manifest.json", required)
    verify_source_inventory(manifest)
    if cases == TICK_CASES:
        tick_archive = manifest.get("tradeArchive")
        minutes = tick_archive.get("minutes") if isinstance(tick_archive, dict) else None
        expected_counts = {str(row[0]): row[3] for row in TICK_CONTROLS.values()}
        if (not isinstance(minutes, dict) or minutes.keys() != expected_counts.keys()
                or any(not isinstance(minutes[stamp], dict) or minutes[stamp].get("trades") != count
                       for stamp, count in expected_counts.items())
                or tick_archive.get("bytes") != ARCHIVE_BYTES or tick_archive.get("sha256") != ARCHIVE_SHA):
            raise ArchiveEvidenceError("UNVERIFIED: expected the pinned SOLUSDT public trades archive")
    results = {}
    sizes = {case: (root / f"{case}.json").stat().st_size for case in cases}
    evidence = {}
    with tempfile.TemporaryDirectory() as checkout:
        extract_oracle(Path(checkout))
        for case in checked_cases:
            reference = read_json(root / f"{case}-expected.json")
            series = reference["series"]
            if len(series["minutes"]) != 3942:
                raise ArchiveEvidenceError("UNVERIFIED: expected 3942 minutes")
            commands = dict(python=[sys.executable, str(Path(__file__).resolve()), "worker", checkout, str(root), case],
                            csharp=["dotnet", str(assembly), "-method", "Simulator.Core.Tests.GridTimingTests.Measure"])
            env = dict(environment(), SIMULATOR_GRID_TIMING="1", SIMULATOR_GRID_ARCHIVE=str(root),
                       SIMULATOR_GRID_SCENARIO=case)
            if case == PARTIAL_REMAINDER:
                position = series["position"]
                if not position or not position["exitLegs"] or position["breakEvenPrice"] is None:
                    raise ArchiveEvidenceError("UNVERIFIED: expected a protected remainder with an executed exit leg")
                verified = {}
                for engine, command in commands.items():
                    with Worker(command, env) as child:
                        verify(child.measure("cold")["result"], summary(series))
                        verified[engine] = child.measure("verify")["verified"]
                        if not verified[engine]:
                            raise ArchiveEvidenceError(f"UNVERIFIED: {engine} remainder verification failed")
                evidence["openRemainderVerified"] = dict(case=case, engines=verified)
                print(f"{case} open remainder verified on both engines", flush=True)
            else:
                results[case] = measure_replay(commands, env, summary(series), case)
                if cases == TICK_CASES:
                    decision = "take_first" if TICK_CONTROLS[case][4] == "TP" else "stop_priority"
                    if [event["decision"] for event in reference["events"] if event["kind"] == "trade_tick_order"] != [decision]:
                        raise ArchiveEvidenceError(f"UNVERIFIED: expected the tick decision for {case}")
                    evidence.setdefault("tradeTickOrderVerified", {})[case] = decision
    write_json(output, dict(head=subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip(),
                            configuration="Release", normalizedBytes=sizes, manifest=manifest, results=results, **evidence))


if __name__ == "__main__":
    if sys.argv[1:2] == ["worker"]:
        python_worker(Path(sys.argv[2]), Path(sys.argv[3]), sys.argv[4])
    else:
        parser = argparse.ArgumentParser(description=__doc__)
        parser.add_argument("--archive", type=Path)
        parser.add_argument("--out", type=Path)
        parser.add_argument("--assembly", required=True, type=Path)
        parser.add_argument("--previous-protocols", type=Path, help="directory with prepared S02.03 fixtures")
        parser.add_argument("--grid-protocols", type=Path, help="directory with prepared S02.04 fixtures")
        parser.add_argument("--signal-protocols", type=Path, help="directory with prepared S02.05 fixtures")
        parser.add_argument("--partial-protocols", type=Path, help="directory with prepared S02.06 fixtures")
        variants = parser.add_mutually_exclusive_group()
        variants.add_argument("--signal-actions", action="store_true", help="measure the two S02.05 signal variants")
        variants.add_argument("--partial", action="store_true", help="measure the two S02.06 partial-exit variants")
        variants.add_argument("--trade-ticks", action="store_true", help="measure the two S02.07 trade-tick variants")
        args = parser.parse_args()
        try:
            if args.previous_protocols is not None:
                previous_protocols(args.assembly.resolve(), args.previous_protocols.resolve())
            elif args.grid_protocols is not None:
                grid_protocols(args.assembly.resolve(), args.grid_protocols.resolve())
            elif args.signal_protocols is not None:
                grid_protocols(args.assembly.resolve(), args.signal_protocols.resolve(), SIGNAL_CASES, "S02.05")
            elif args.partial_protocols is not None:
                grid_protocols(args.assembly.resolve(), args.partial_protocols.resolve(),
                               (*PARTIAL_CASES, PARTIAL_REMAINDER), "S02.06")
            elif args.archive is not None and args.out is not None:
                if args.trade_ticks:
                    cases = TICK_CASES
                elif args.partial:
                    cases = PARTIAL_CASES
                else:
                    cases = SIGNAL_CASES if args.signal_actions else CASES
                benchmark(args.archive.resolve(), args.assembly.resolve(), args.out, cases)
            else:
                parser.error("provide --archive and --out or --previous-protocols")
        except ArchiveEvidenceError as error:
            raise SystemExit(str(error)) from error
