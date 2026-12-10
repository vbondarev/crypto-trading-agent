"""Measure S02.03 on the verified normalized archive, or verify the legacy protocol."""

import argparse
from contextlib import ExitStack
import json
import os
from pathlib import Path
import platform
import subprocess
import sys
import tempfile
from time import perf_counter_ns

from money_replay import ArchiveEvidenceError, SIDES, expected, prepare, replay, verify_archive
from s01_benchmark import RESULT_PREFIX, Worker, milliseconds, order, summarize, verify
from s01_replay import FIXTURES, extract_oracle, read_json, use_oracle, write_json


PHASES = ("prepare", "replay", "full")


def summary(result):
    return dict(count=len(result["minutes"]), closed=len(result["trades"]), totalNet=result["totalNet"],
                funding=result["funding"], finalBudget=result["finalBudget"])


def python_worker(checkout, root, side):
    simulate = use_oracle(checkout)
    source = prepared = cold = None

    def prepare_source():
        return prepare(source, side)

    def full():
        return replay(prepare_source(), simulate)

    for line in sys.stdin:
        request = json.loads(line)
        phase = request["phase"]
        if phase == "cold":
            source = read_json(root / "full.json")
            prepared = prepare_source()
            cold = replay(prepared, simulate)
            result, trades, minutes = cold
            reply = dict(runtime=platform.python_version(), result=dict(count=len(minutes), closed=len(trades),
                         totalNet=result["total_net"], funding=result["funding"], finalBudget=result["budget_final"]))
        else:
            if source is None:
                source = read_json(root / "full.json")
                prepared = prepare_source()
            if phase == "verify":
                reference = read_json(root / f"full-{side}.json")
                for result in (cold if cold is not None else full(), replay(prepared, simulate)):
                    verify(expected(prepared, simulate, result), reference)
                reply = dict(verified=True)
            else:
                operation = dict(prepare=prepare_source, replay=lambda: replay(prepared, simulate), full=full)[phase]
                start = perf_counter_ns()
                for _ in range(request["iterations"]):
                    last = operation()
                reply = dict(elapsedMs=milliseconds(start, perf_counter_ns()))
                del last
        print(RESULT_PREFIX + json.dumps(reply), flush=True)


def environment():
    return dict(os.environ, PYTHONDONTWRITEBYTECODE="1", DOTNET_CLI_TELEMETRY_OPTOUT="1",
                TESTINGPLATFORM_TELEMETRY_OPTOUT="1")


def legacy(assembly):
    command = ["dotnet", str(assembly), "-method", "Simulator.Core.Tests.S01TimingTests.MeasureSol014"]
    for side in ("", *SIDES):
        root = FIXTURES.parent / "S02.01" if side else FIXTURES
        input_name = "input.json" if side else "sol-014-input.json"
        reference = f"{side}-expected.json" if side else "sol-014-expected.json"
        expected_result = read_json(root / reference)
        env = dict(environment(), SIMULATOR_S01_BENCHMARK="1", SIMULATOR_S01_FIXTURE=str(root / input_name),
                   SIMULATOR_SERIES_SIDE=side)
        with Worker(command, env) as worker:
            result = worker.measure("cold")
        if result["configuration"] != "Release":
            raise ValueError("Expected Release configuration")
        verify(result["result"], expected_result)
        print(f"Legacy protocol verified for {side or 'SOL-014'}", flush=True)


def measure(root, side, commands):
    env = dict(environment(), SIMULATOR_MONEY_TIMING="1", SIMULATOR_MONEY_ARCHIVE=str(root),
               SIMULATOR_MONEY_SIDE=side)
    return measure_replay(commands, env, summary(read_json(root / f"full-{side}.json")), side)


def measure_replay(commands, env, reference, label, *, initial_batch=100, operations=PHASES, observe=None):
    phases, runtimes, observations = {}, {}, {}
    cold = {engine: [] for engine in commands}
    for i in range(5):
        for engine in order(i):
            start = perf_counter_ns()
            with Worker(commands[engine], env) as child:
                result = child.measure("cold")
                cold[engine].append(milliseconds(start, perf_counter_ns()))
                verify(result["result"], reference)
                if not child.measure("verify")["verified"]:
                    raise ValueError(f"Unverified cold result: {engine}")
                runtimes[engine] = result["runtime"]
    phases["process"] = summarize(cold)

    with ExitStack() as stack:
        children = {engine: stack.enter_context(Worker(cmd, env)) for engine, cmd in commands.items()}
        for engine, child in children.items():
            if not child.measure("verify")["verified"]:
                raise ValueError(f"Unverified warm result: {engine}")
        if observe is not None:
            observations = {engine: child.measure(observe) for engine, child in children.items()}
        for phase in operations:
            size = initial_batch
            while min(children[engine].measure(phase, size)["elapsedMs"] for engine in order(0)) < 10:
                size *= 2
            samples = {engine: [] for engine in commands}
            for i in range(25):
                for engine in order(i):
                    elapsed = children[engine].measure(phase, size)["elapsedMs"]
                    if i >= 5:
                        samples[engine].append(elapsed / size)
            phases[phase] = dict(batchSize=size, **summarize(samples))
            print(label, phase, phases[phase]["timings"], flush=True)
    result = dict(versions=runtimes, phases=phases)
    if observe is not None:
        result["observations"] = observations
    return result


def verify_source_inventory(manifest):
    sources = manifest.get("sources")
    if (not isinstance(sources, dict) or len(sources) != 14
            or any(not isinstance(source, dict) or type(source.get("bytes")) is not int
                   or source["bytes"] <= 0 for source in sources.values())
            or sum(source["bytes"] for source in sources.values()) != 486510):
        raise ArchiveEvidenceError("UNVERIFIED: expected the verified A-C archive")


def benchmark(root, assembly, output):
    manifest = verify_archive(root, "manifest.json", ["full.json", "full-LONG.json", "full-SHORT.json"])
    verify_source_inventory(manifest)
    if len(read_json(root / "full.json")["trade"]) != 3942:
        raise ArchiveEvidenceError("UNVERIFIED: expected 3942 execution minutes")

    results = {}
    with tempfile.TemporaryDirectory() as checkout:
        extract_oracle(Path(checkout))
        for side in SIDES:
            commands = dict(
                python=[sys.executable, str(Path(__file__).resolve()), "worker", checkout, str(root), side],
                csharp=["dotnet", str(assembly), "-method", "Simulator.Core.Tests.MoneyTimingTests.Measure"],
            )
            results[side] = measure(root, side, commands)
    write_json(output, dict(head=subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip(),
                            configuration="Release", normalizedBytes=(root / "full.json").stat().st_size,
                            manifest=manifest, results=results))


if __name__ == "__main__":
    if sys.argv[1:2] == ["worker"]:
        python_worker(Path(sys.argv[2]), Path(sys.argv[3]), sys.argv[4])
    else:
        parser = argparse.ArgumentParser(description=__doc__)
        parser.add_argument("--archive", type=Path)
        parser.add_argument("--assembly", type=Path, required=True)
        parser.add_argument("--out", type=Path)
        parser.add_argument("--legacy-only", action="store_true")
        args = parser.parse_args()
        if args.legacy_only:
            legacy(args.assembly.resolve())
        elif args.archive is not None and args.out is not None:
            try:
                benchmark(args.archive.resolve(), args.assembly.resolve(), args.out)
            except ArchiveEvidenceError as error:
                raise SystemExit(str(error)) from error
        else:
            parser.error("provide --archive and --out, or use --legacy-only")
