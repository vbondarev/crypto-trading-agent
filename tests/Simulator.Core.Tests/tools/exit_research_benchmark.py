"""Measure warmed exit-filter preparation and exit-matrix replay on verified slices."""

import argparse
import json
from pathlib import Path
import platform
import subprocess
import sys
import tempfile
from time import perf_counter_ns

from exit_research_replay import data_from
from money_benchmark import environment, measure_replay
from money_replay import ArchiveEvidenceError, verify_archive
from s01_benchmark import RESULT_PREFIX, milliseconds
from s01_replay import extract_oracle, read_json, use_oracle, write_json
from veles_replay import InMemoryJournal


CASES = ("two-days", "seven-days")


def worker(checkout, root, name):
    use_oracle(checkout)
    from simulator.exit_matrix import choose_on_training, compare_window, describe_exit_validation, exit_cases
    from simulator.signals import ClosedSeries, signal_events
    from simulator.retention import read_entry_signals

    class EntryEvidence(InMemoryJournal):
        def read_bytes(self):
            return self.csv_text.encode("utf-8")

    value = read_json(root / (name + ".json"))
    rows, marks, funding, instrument, warm = data_from(value)
    data = ([row[:5] for row in rows], marks, funding, instrument)
    source = ClosedSeries(rows, warm)
    plan = value["plan"]
    start, end = value["start"], value["end"]
    split = plan["validation_start_ms"]
    windows = {"train": (start, split), "validation": (split, end), "year": (start, end)}
    pair, = plan["pairs"]
    signals, _ = read_entry_signals(EntryEvidence(value["signalsCsv"]), pair["entry_id"], rows, start, end)
    cases = exit_cases(plan["take_profits"], plan["protections"])

    def prepare():
        result = {}
        for label, (first, last) in windows.items():
            events, coverage = {}, {}
            for name, groups in plan["filters"].items():
                coverage[name] = {}
                events[name] = signal_events(groups, source, first+1, last+1, "union_closes", coverage=coverage[name])
            result[label] = events, coverage
        return result

    def execute(prepared):
        summaries_by_window, matrix, trades = {}, [], []
        selection = None
        status, reasons = "NOT_CHECKED", ["no_training_selection"]
        for label, window in windows.items():
            chosen = cases if label == "train" else [case for case in cases if case[0] == selection]
            summaries, journal = [], {}
            if chosen and any(window[0] < ts <= window[1] for ts in signals):
                events, coverage = prepared[label]
                summaries, journal = compare_window(data, signals, events, pair["engine"], chosen, window, plan["rules"],
                                                    filter_coverage=coverage)
            if label == "train":
                best = choose_on_training(summaries)
                selection = best["case"] if best is not None else None
            if label == "validation" and selection:
                if summaries:
                    row, = summaries
                    status, reasons = describe_exit_validation(row["net_usdt"], row["risk_pass"], row["retention_pass"],
                        row["strong_retention"]["missed_evaluable"], plan["rules"]["minimum_strong_observations"],
                        risk_breaches=row["risk_breaches"], signal_coverage_pass=row["signal_coverage_pass"])
                else:
                    status, reasons = "UNVERIFIED", ["no_entry_signals"]
                    case_id, take, protection = chosen[0]
                    matrix.append((pair["id"], label, case_id, take["id"], protection["id"], 0, status))
            summaries_by_window[label] = summaries
            matrix.extend((pair["id"], label, row["case"], row["take"], row["protection"], row["raw_signals"],
                           status if label == "validation" else "") for row in summaries)
            trades.extend(dict(pair=pair["id"], window=label, case=case, **row)
                          for case, rows in journal.items() for row in rows)
        pair_report = dict(id=pair["id"], entry_id=pair["entry_id"], windows=summaries_by_window,
                           selection_validated=status == "PASSED", validation_status=status, validation_reason=reasons[0],
                           validation_reasons=reasons, selected_on_training=selection)
        return pair_report, matrix, trades

    cached = current = None
    for line in sys.stdin:
        request = json.loads(line)
        phase = request["phase"]
        if cached is None:
            cached = prepare()
            current = execute(cached)
        if phase == "cold":
            report, _, journal = current
            result = dict(training=len(report["windows"]["train"]), selected=report["selected_on_training"],
                          status=report["validation_status"], trades=len(journal))
            reply = dict(runtime=platform.python_version(), result=result)
        elif phase == "verify":
            expected = read_json(root / (name + "-expected.json"))
            matrix = [(row["pair"], row["window"], row["case"], row["take"], row["protection"], int(row["raw_signals"]),
                       row["validation_status"]) for row in expected["matrix"]]
            keys = ("pair", "window", "case", "entry_utc", "exit_utc", "exit_reason")
            def identity(rows):
                return [tuple(row[key] for key in keys) for row in rows]
            if (current[0] != expected["pairs"][0] or current[1] != matrix
                    or identity(current[2]) != identity(expected["trades"])):
                raise ValueError(f"{name}: matrix differs from the pinned standard run")
            reply = dict(verified=True)
        else:
            operation = dict(prepare=prepare, replay=lambda: execute(cached), full=lambda: execute(prepare()))[phase]
            start_ns = perf_counter_ns()
            for _ in range(request["iterations"]):
                last = operation()
            elapsed = milliseconds(start_ns, perf_counter_ns())
            del last
            reply = dict(elapsedMs=elapsed)
        print(RESULT_PREFIX + json.dumps(reply), flush=True)


def benchmark(root, assembly, output):
    manifest = verify_archive(root, "manifest.json", [name + suffix for name in CASES for suffix in (".json", "-expected.json")])
    if len(manifest["sources"]) != 1063:
        raise ArchiveEvidenceError("UNVERIFIED: annual source inventory changed")
    results = {}
    with tempfile.TemporaryDirectory() as checkout:
        extract_oracle(Path(checkout))
        for name in CASES:
            commands = {
                "python": [sys.executable, str(Path(__file__).resolve()), "worker", checkout, str(root), name],
                "csharp": ["dotnet", str(assembly), "-method", "Simulator.Core.Tests.ExitResearchTimingTests.Measure"],
            }
            env = dict(environment(), SIMULATOR_EXIT_RESEARCH_TIMING="1", SIMULATOR_EXIT_RESEARCH_ARCHIVE=str(root),
                       SIMULATOR_EXIT_RESEARCH_SCENARIO=name)
            reference = read_json(root / (name + "-expected.json"))
            pair, = reference["pairs"]
            summary = dict(training=len(pair["windows"]["train"]), selected=pair["selected_on_training"],
                           status=pair["validation_status"], trades=len(reference["trades"]))
            results[name] = measure_replay(commands, env, summary, name, initial_batch=1)
    write_json(output, dict(head=subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip(),
                            configuration="Release", sourceCount=len(manifest["sources"]), windows=manifest["windows"],
                            files=manifest["fixtureSha256"], results=results))


if __name__ == "__main__":
    if sys.argv[1:2] == ["worker"]:
        worker(Path(sys.argv[2]), Path(sys.argv[3]), sys.argv[4])
    else:
        parser = argparse.ArgumentParser(description=__doc__)
        parser.add_argument("--archive", required=True, type=Path)
        parser.add_argument("--assembly", required=True, type=Path)
        parser.add_argument("--out", required=True, type=Path)
        args = parser.parse_args()
        benchmark(args.archive.resolve(), args.assembly.resolve(), args.out)
