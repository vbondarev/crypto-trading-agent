"""Measure the S02.08 series build on pinned continuous and split inputs."""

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
from series_replay import evaluate, prepare, projection


CASES = ("continuous", "split")


def summary(output):
    return dict(candles=sum(map(len, output["candles"].values())),
                indicatorSeries=sum(bool(item["closeTimes"]) for item in output["series"]),
                points=sum(len(item["values"]) for item in output["series"]),
                samples=sum(len(item["samples"]) for item in output["series"]))


def worker(checkout, root, case):
    use_oracle(checkout)
    path = root / (case + ".json")
    source = prepared = cold = None

    def read_source():
        return prepare(read_json(path))

    def prepare_source():
        rows, warm, intervals, specs, queries = source
        return ([bar.copy() for bar in rows], {tf: [bar.copy() for bar in bars] for tf, bars in warm.items()},
                list(intervals), [spec.copy() for spec in specs], list(queries))

    def full():
        return evaluate(prepare_source())

    for line in sys.stdin:
        request = json.loads(line)
        phase = request["phase"]
        if phase == "cold":
            source = read_source()
            prepared = prepare_source()
            cold = evaluate(prepared)
            reply = dict(runtime=platform.python_version(), result=summary(cold))
        else:
            if source is None:
                source = read_source()
                prepared = prepare_source()
            if phase == "verify":
                expected = read_json(root / (case + "-expected.json"))
                for variant in (cold if cold is not None else full(), evaluate(prepared)):
                    if projection(variant) != expected:
                        raise ValueError(f"{case}: Python series differ from the pinned fixture")
                reply = dict(verified=True)
            else:
                operation = dict(prepare=prepare_source, replay=lambda: evaluate(prepared), full=full)[phase]
                start = perf_counter_ns()
                for _ in range(request["iterations"]):
                    last = operation()
                reply = dict(elapsedMs=milliseconds(start, perf_counter_ns()))
                del last
        print(RESULT_PREFIX + json.dumps(reply), flush=True)


def benchmark(root, assembly, output):
    required = [case + suffix for case in CASES for suffix in (".json", "-expected.json")]
    manifest = verify_archive(root, "manifest.json", required)
    verify_source_inventory(manifest)
    results, sizes = {}, {}
    with tempfile.TemporaryDirectory() as checkout:
        extract_oracle(Path(checkout))
        for case in CASES:
            path = root / (case + ".json")
            sizes[case] = path.stat().st_size
            expected = summary(read_json(root / (case + "-expected.json")))
            if expected != dict(candles=5058, indicatorSeries=44, points=55638, samples=360):
                raise ArchiveEvidenceError(f"UNVERIFIED: unexpected series inventory for {case}")
            commands = dict(python=[sys.executable, str(Path(__file__).resolve()), "worker", checkout, str(root), case],
                            csharp=["dotnet", str(assembly), "-method", "Simulator.Core.Tests.ClosedSeriesTimingTests.Measure"])
            env = dict(environment(), SIMULATOR_SERIES_TIMING="1", SIMULATOR_SERIES_ARCHIVE=str(root),
                       SIMULATOR_SERIES_SCENARIO=case)
            results[case] = measure_replay(commands, env, expected, case)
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
