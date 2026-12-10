"""Measure S02.10 catalog construction and signal scheduling on pinned inputs."""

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
from research_replay import CASES, build_series, decode, freeze_signals, schedule
from s01_benchmark import RESULT_PREFIX, milliseconds
from s01_replay import extract_oracle, read_json, use_oracle, write_json


def summary(events):
    return {family: dict(events=len(stage["events"]), undefined=stage["coverage"]["groups"][0]["undefined"])
            for family, stage in events.items()}


def worker(checkout, root, name):
    use_oracle(checkout)
    fixture = prepared = cached = None

    def initialize():
        nonlocal fixture, prepared, cached
        fixture = read_json(root / (name + ".json"))
        prepared = decode(fixture)
        cached = prepare()

    def prepare():
        return build_series(prepared, [item["argument"] for item in fixture["series"]])

    def replay(source):
        return schedule(source, fixture["filters"], fixture["startMs"], fixture["endMs"])

    def full():
        return replay(prepare())

    def verify():
        result = replay(cached)
        if freeze_signals(result) != fixture["signals"]:
            raise ValueError(f"{name}: signal events differ from the oracle")
        for item in fixture["series"]:
            if cached.series(item["argument"]) != (fixture["closeTimes"], item["values"]):
                raise ValueError(f"{name}: {item['argument']['name']} differs from the oracle")

    for line in sys.stdin:
        request = json.loads(line)
        phase = request["phase"]
        if fixture is None:
            initialize()
        if phase == "cold":
            reply = dict(runtime=platform.python_version(), result=summary(replay(cached)))
        elif phase == "verify":
            verify()
            reply = dict(verified=True)
        else:
            operation = dict(prepare=prepare, replay=lambda: replay(cached), full=full)[phase]
            start = perf_counter_ns()
            for _ in range(request["iterations"]):
                last = operation()
            reply = dict(elapsedMs=milliseconds(start, perf_counter_ns()))
            del last
        print(RESULT_PREFIX + json.dumps(reply), flush=True)


def benchmark(root, assembly, output):
    manifest = verify_archive(root, "manifest.json", [name + ".json" for name in CASES])
    verify_source_inventory(manifest)
    results, sizes = {}, {}
    with tempfile.TemporaryDirectory() as checkout:
        extract_oracle(Path(checkout))
        for name in CASES:
            path = root / (name + ".json")
            sizes[name] = path.stat().st_size
            commands = {
                "python": [sys.executable, str(Path(__file__).resolve()), "worker", checkout, str(root), name],
                "csharp": ["dotnet", str(assembly), "-method", "Simulator.Core.Tests.ResearchTimingTests.Measure"],
            }
            env = dict(environment(), SIMULATOR_RESEARCH_TIMING="1", SIMULATOR_RESEARCH_ARCHIVE=str(root),
                       SIMULATOR_RESEARCH_SCENARIO=name)
            results[name] = measure_replay(commands, env, summary(read_json(path)["signals"]), name, initial_batch=1)
    write_json(output, dict(head=subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip(),
                            configuration="Release", normalizedBytes=sizes, manifest=manifest, results=results))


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
