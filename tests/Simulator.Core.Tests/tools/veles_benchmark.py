"""Measure archive preparation and report comparison on pinned XRPUSDT inputs."""

import argparse
import json
from pathlib import Path
import platform
import subprocess
import sys
import tempfile
from time import perf_counter_ns

from money_benchmark import environment, measure_replay
from money_replay import ArchiveEvidenceError, verify_archive
from s01_benchmark import RESULT_PREFIX, milliseconds
from s01_replay import extract_oracle, read_json, use_oracle, write_json
from veles_replay import ARCHIVES, compare, historical, pinned_summary, read_sources


def summary(result):
    journal = result["deals"]
    return dict(paired=journal["matching_entries"], matchingExitTimes=journal["matching_exit_times"],
                balanced=journal["platform_rows"], local=journal["local_rows"])


def worker(checkout, root, name):
    use_oracle(checkout)
    summarize = pinned_summary()
    files = read_json(root / "manifest.json")["windows"][name]["files"]
    cached = current = None

    def prepare():
        return historical(read_sources(root / name, files))

    for line in sys.stdin:
        request = json.loads(line)
        phase = request["phase"]
        if cached is None:
            cached = prepare()
            current = compare(cached, summarize)
        if phase == "cold":
            reply = dict(runtime=platform.python_version(), result=summary(current))
        elif phase == "verify":
            if current != read_json(root / name / "expected.json"):
                raise ValueError(f"{name}: retained comparison differs from pinned Python results")
            reply = dict(verified=True)
        else:
            operation = dict(prepare=prepare, replay=lambda: compare(cached, summarize),
                             full=lambda: compare(prepare(), summarize))[phase]
            start = perf_counter_ns()
            for _ in range(request["iterations"]):
                last = operation()
            elapsed = milliseconds(start, perf_counter_ns())
            del last
            reply = dict(elapsedMs=elapsed)
        print(RESULT_PREFIX + json.dumps(reply), flush=True)


def benchmark(root, assembly, output):
    manifest = verify_archive(root, "manifest.json", [name + "/expected.json" for name in ARCHIVES])
    results = {}
    with tempfile.TemporaryDirectory() as checkout:
        extract_oracle(Path(checkout))
        for name in ARCHIVES:
            commands = {
                "python": [sys.executable, str(Path(__file__).resolve()), "worker", checkout, str(root), name],
                "csharp": ["dotnet", str(assembly), "-method", "Simulator.Core.Tests.VelesTimingTests.Measure"],
            }
            env = dict(environment(), SIMULATOR_VELES_TIMING="1", SIMULATOR_VELES_ARCHIVE=str(root),
                       SIMULATOR_VELES_SCENARIO=name)
            expected = summary(read_json(root / name / "expected.json"))
            results[name] = measure_replay(commands, env, expected, name, initial_batch=1)
    write_json(output, dict(head=subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip(),
                            configuration="Release", manifest=manifest, results=results))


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
