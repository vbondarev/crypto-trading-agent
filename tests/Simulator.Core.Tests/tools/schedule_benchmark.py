"""Measure the S02.09 preparation and signal scheduling on pinned inputs."""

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
from schedule_replay import BASELINE, SHARED_HISTORY, collect_calls, decode, direct_schedule, read_archive_case


CASES = ("union", "per-group")


def summary(output):
    return {stage: dict(events=len(result["events"]),
                        checkedCount=sum(group["checked"] for group in result["coverage"]["groups"]),
                        undefined=sum(group["undefined"] for group in result["coverage"]["groups"]))
            for stage, result in output.items()}


def worker(checkout, root, case):
    use_oracle(checkout)
    path = root / (case + ".json")
    source = calls = prepared = cold = None

    def read_source():
        nonlocal calls
        decoded = decode(read_archive_case(path))
        calls = collect_calls(decoded["config"], decoded["override"])
        return decoded

    def prepare_source():
        rows = [bar.copy() for bar in source["rows"]]
        warm = {tf: [bar.copy() for bar in bars] for tf, bars in source["warm"].items()}
        return source["source_type"](rows, warm)

    def full():
        return direct_schedule(calls, prepare_source())

    for line in sys.stdin:
        request = json.loads(line)
        phase = request["phase"]
        if phase == "cold":
            source = read_source()
            prepared = prepare_source()
            cold = direct_schedule(calls, prepared)
            reply = dict(runtime=platform.python_version(), result=summary(cold))
        else:
            if source is None:
                source = read_source()
                prepared = prepare_source()
            if phase == "verify":
                expected = read_json(root / (case + "-expected.json"))["schedule"]
                for variant in (cold if cold is not None else full(), direct_schedule(calls, prepared)):
                    if variant != expected:
                        raise ValueError(f"{case}: schedule differs from replay_prepared")
                reply = dict(verified=True)
            else:
                operation = dict(prepare=prepare_source, replay=lambda: direct_schedule(calls, prepared), full=full)[phase]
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
            expected = summary(read_json(root / (case + "-expected.json"))["schedule"])
            if tuple(expected[stage]["events"] for stage in ("Entry", "Exit", "Add", "Stop")) != BASELINE[case][0]:
                raise ArchiveEvidenceError(f"UNVERIFIED: unexpected events inventory for {case}")
            commands = dict(python=[sys.executable, str(Path(__file__).resolve()), "worker", checkout, str(root), case],
                            csharp=["dotnet", str(assembly), "-method", "Simulator.Core.Tests.SignalScheduleTimingTests.Measure"])
            env = dict(environment(), SIMULATOR_SCHEDULE_TIMING="1", SIMULATOR_SCHEDULE_ARCHIVE=str(root),
                       SIMULATOR_SCHEDULE_SCENARIO=case)
            results[case] = measure_replay(commands, env, expected, case)
    write_json(output, dict(head=subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip(),
                            configuration="Release", normalizedBytes=sizes,
                            sharedHistoryBytes=(root / SHARED_HISTORY).stat().st_size
                            if SHARED_HISTORY in manifest["fixtureSha256"] else 0,
                            manifest=manifest, results=results))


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
