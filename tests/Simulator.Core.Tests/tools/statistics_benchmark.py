"""Measure scheduling plus reported replay, serialization, and both together."""

import argparse
import json
from pathlib import Path
import platform
import subprocess
import sys
import tempfile
from time import perf_counter_ns

from money_benchmark import environment, measure_replay, verify_source_inventory
from money_replay import ArchiveEvidenceError, verify_archive
from s01_benchmark import RESULT_PREFIX, milliseconds
from s01_replay import extract_oracle, read_json, use_oracle, write_json
from statistics_replay import CASES, encode, prepare, replay, source_hashes


def summary(result, minute_count):
    return dict(minutes=minute_count, closed=result["closed"], stopExits=result["stop_exits"],
                equityDrawdown=result["equity_dd"], economicNet=result["economic_net"])


def worker(checkout, root, name):
    use_oracle(checkout)
    path = root / (name + ".json")
    fixture = prepared = current = metadata = None
    minute_count = 0

    def execute():
        nonlocal minute_count
        observed = []

        def observe(*point):
            observed.append(point)

        config, cached, override = prepared
        _, marks, funding, instrument = cached.execution_data
        fresh = type(cached)(cached.source, marks, funding, instrument, trade_ticks=cached.trade_ticks)
        output = replay((config, fresh, override), on_minute=observe)
        minute_count = len(observed)
        return output, observed

    def serialize(output):
        return encode(fixture["input"], metadata, output[0])

    for line in sys.stdin:
        request = json.loads(line)
        phase = request["phase"]
        if fixture is None:
            fixture = read_json(path)
            metadata = dict(fixture["evidence"], source_sha256=source_hashes())
            prepared = prepare(fixture["input"], recompute_signals=True)
            current = execute()
        if phase == "cold":
            serialize(current)
            reply = dict(runtime=platform.python_version(), result=summary(current[0][0], minute_count))
        elif phase == "verify":
            if {key: value.decode("utf-8") for key, value in serialize(current).items()} != fixture["expected"]:
                raise ValueError(f"{name}: artifacts differ from pinned Python results")
            if [list(value) for value in current[1]] != fixture["minuteCallback"]:
                raise ValueError(f"{name}: minute callback differs from pinned Python results")
            reply = dict(verified=True)
        else:
            operation = dict(prepare=execute, replay=lambda: serialize(current), full=lambda: serialize(execute()))[phase]
            start = perf_counter_ns()
            for _ in range(request["iterations"]):
                last = operation()
            elapsed = milliseconds(start, perf_counter_ns())
            del last
            reply = dict(elapsedMs=elapsed)
        print(RESULT_PREFIX + json.dumps(reply), flush=True)


def benchmark(root, assembly, output):
    manifest = verify_archive(root, "manifest.json", [name + ".json" for name in CASES])
    verify_source_inventory(manifest)
    results, sizes = {}, {}
    with tempfile.TemporaryDirectory() as checkout:
        extract_oracle(Path(checkout))
        for name in CASES:
            path = root / (name + ".json")
            fixture = read_json(path)
            sizes[name] = dict(fixtureBytes=path.stat().st_size,
                               artifacts={key: len(value.encode("utf-8")) for key, value in fixture["expected"].items()})
            commands = {
                "python": [sys.executable, str(Path(__file__).resolve()), "worker", checkout, str(root), name],
                "csharp": ["dotnet", str(assembly), "-method", "Simulator.Core.Tests.ReplayStatisticsTimingTests.Measure"],
            }
            env = dict(environment(), SIMULATOR_STATISTICS_TIMING="1", SIMULATOR_STATISTICS_ARCHIVE=str(root),
                       SIMULATOR_STATISTICS_SCENARIO=name)
            result = json.loads(fixture["expected"]["results.json"])["results"][0]
            expected = summary(result, len(fixture["minuteCallback"]))
            results[name] = measure_replay(commands, env, expected, name, initial_batch=1)
    write_json(output, dict(head=subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip(),
                            configuration="Release", sizes=sizes, manifest=manifest, results=results))


if __name__ == "__main__":
    if sys.argv[1:2] == ["worker"]:
        worker(Path(sys.argv[2]), Path(sys.argv[3]), sys.argv[4])
    else:
        parser = argparse.ArgumentParser(description=__doc__)
        parser.add_argument("--archive", required=True, type=Path)
        parser.add_argument("--assembly", required=True, type=Path)
        parser.add_argument("--out", required=True, type=Path)
        args = parser.parse_args()
        try:
            benchmark(args.archive.resolve(), args.assembly.resolve(), args.out)
        except ArchiveEvidenceError as error:
            raise SystemExit(str(error)) from error
