"""Measure a frozen S01 or S02.01 scenario in Python and the .NET test assembly."""

import argparse
from collections import deque
from contextlib import ExitStack
import json
import math
import os
from pathlib import Path
import platform
import queue
import statistics
import subprocess
import sys
import tempfile
import threading
from time import perf_counter_ns

from s01_replay import FIXTURES, ORACLE_SHA, extract_oracle, prepare_input, project, read_json, replay, sha256, use_oracle, write_json


PHASES = ("prepare", "replay", "endToEnd")
RESULT_PREFIX = "S01_RESULT="


def milliseconds(start, end):
    return (end - start) / 1_000_000


def python_worker(oracle, fixture):
    simulate = use_oracle(oracle)
    side = os.environ.get("SIMULATOR_SERIES_SIDE") or None

    def prepare(path):
        return prepare_input(read_json(path), series_side=side)

    prepared = None
    for line in sys.stdin:
        request = json.loads(line)
        phase, iterations = request["phase"], request["iterations"]
        if phase == "cold":
            start = perf_counter_ns()
            scenario = prepare(fixture)
            after_prepare = perf_counter_ns()
            result = replay(scenario, simulate)
            after_replay = perf_counter_ns()
            if side:
                from s02_replay import project_series
                projection = project_series(result, scenario)
            else:
                projection = project(result, scenario[2])
            response = dict(prepare=milliseconds(start, after_prepare),
                            replay=milliseconds(after_prepare, after_replay),
                            endToEnd=milliseconds(start, after_replay),
                            result=projection, runtime=platform.python_version())
        else:
            if phase == "replay" and prepared is None:
                prepared = prepare(fixture)
            operation = {"prepare": lambda: prepare(fixture), "replay": lambda: replay(prepared, simulate),
                         "endToEnd": lambda: replay(prepare(fixture), simulate)}[phase]
            start = perf_counter_ns()
            for _ in range(iterations):
                last = operation()
            response = dict(elapsedMs=milliseconds(start, perf_counter_ns()))
            del last
        print(RESULT_PREFIX + json.dumps(response, separators=(",", ":")), flush=True)


class Worker:
    def __init__(self, command, env):
        self.process = subprocess.Popen(command, env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                        stderr=subprocess.STDOUT, text=True, encoding="utf-8", errors="replace")
        self.replies = queue.Queue()
        self.log = deque(maxlen=30)
        self.reader = threading.Thread(target=self.read_replies, daemon=True)
        self.reader.start()

    def read_replies(self):
        for line in self.process.stdout:
            if line.startswith(RESULT_PREFIX):
                self.replies.put(line[len(RESULT_PREFIX):])
            else:
                self.log.append(line.rstrip())
        self.replies.put(None)

    def measure(self, phase, iterations=1):
        try:
            self.process.stdin.write(json.dumps(dict(phase=phase, iterations=iterations)) + "\n")
            self.process.stdin.flush()
            reply = self.replies.get(timeout=60)
            if reply is not None:
                return json.loads(reply)
        except (BrokenPipeError, queue.Empty) as e:
            raise RuntimeError("\n".join(self.log) or "The S01 worker did not respond.") from e
        raise RuntimeError("\n".join(self.log) or "The S01 worker exited before replying.")

    def __enter__(self):
        return self

    def __exit__(self, exc_type, _, __):
        self.process.stdin.close()
        try:
            code = self.process.wait(timeout=10)
            if code and exc_type is None:
                raise RuntimeError(f"S01 worker exited with {code}:\n" + "\n".join(self.log))
        except subprocess.TimeoutExpired:
            self.process.kill()
            self.process.wait()
            if exc_type is None:
                raise
        finally:
            self.reader.join()
            self.process.stdout.close()


def verify(actual, expected, field="result"):
    if isinstance(expected, dict) and isinstance(actual, dict) and actual.keys() == expected.keys():
        for key, value in expected.items():
            verify(actual[key], value, f"{field}.{key}")
    elif isinstance(expected, list) and isinstance(actual, list) and len(expected) == len(actual):
        for i, value in enumerate(expected):
            verify(actual[i], value, f"{field}[{i}]")
    elif type(expected) is float and type(actual) in (int, float):
        if not math.isclose(actual, expected, rel_tol=0, abs_tol=1e-9):
            raise ValueError(f"{field}: expected {expected!r}, got {actual!r}")
    elif type(expected) is not type(actual) or expected != actual:
        raise ValueError(f"{field}: expected {expected!r}, got {actual!r}")


def stats(samples):
    return dict(medianMs=statistics.median(samples), minMs=min(samples), maxMs=max(samples))


def summarize(samples):
    timings = {engine: stats(values) for engine, values in samples.items()}
    return dict(timings=timings, pythonOverCsharp=timings["python"]["medianMs"] / timings["csharp"]["medianMs"],
                samplesMs=samples)


def order(index):
    return ("python", "csharp") if index % 2 == 0 else ("csharp", "python")


def benchmark(assembly, output, side=None):
    directory = FIXTURES.parent / "S02.01" if side else FIXTURES
    fixture = directory / ("input.json" if side else "sol-014-input.json")
    expected_path = directory / (f"{side}-expected.json" if side else "sol-014-expected.json")
    manifest = read_json(directory / "manifest.json")
    if manifest["pythonCommit"] != ORACLE_SHA:
        raise ValueError("Unexpected oracle revision")
    for path in (fixture, expected_path):
        if sha256(path) != manifest["fixtureSha256"][path.name]:
            raise ValueError(f"Fixture SHA-256 mismatch: {path}")
    expected = read_json(expected_path)
    env = dict(os.environ, SIMULATOR_SERIES_SIDE=side or "", SIMULATOR_S01_BENCHMARK="1", SIMULATOR_S01_FIXTURE=str(fixture),
               DOTNET_CLI_TELEMETRY_OPTOUT="1", TESTINGPLATFORM_TELEMETRY_OPTOUT="1", PYTHONDONTWRITEBYTECODE="1")
    counts = dict(coldProcesses=5, warmupBatches=5, measuredBatches=20, initialBatchSize=100, minimumBatchMs=10)
    cold = {phase: {"python": [], "csharp": []} for phase in (*PHASES, "process")}
    warm = {}
    runtimes = {}
    configuration = None
    with tempfile.TemporaryDirectory(prefix="s01-python-") as oracle:
        extract_oracle(Path(oracle))
        commands = {
            "python": [sys.executable, str(Path(__file__).resolve()), "worker", oracle, str(fixture)],
            "csharp": ["dotnet", str(assembly.resolve()), "-method",
                       "Simulator.Core.Tests.S01TimingTests.MeasureSol014"],
        }
        for i in range(counts["coldProcesses"]):
            for engine in order(i):
                start = perf_counter_ns()
                with Worker(commands[engine], env) as worker:
                    sample = worker.measure("cold")
                    wall = milliseconds(start, perf_counter_ns())
                verify(sample.pop("result"), expected)
                runtimes[engine] = sample["runtime"]
                if engine == "csharp":
                    configuration = sample.get("configuration")
                    if configuration != "Release":
                        raise ValueError(f"Expected a Release build for S01, got {configuration!r}")
                for phase in PHASES:
                    cold[phase][engine].append(sample[phase])
                cold["process"][engine].append(wall)

        with ExitStack() as stack:
            workers = {engine: stack.enter_context(Worker(command, env)) for engine, command in commands.items()}
            for phase in PHASES:
                size = counts["initialBatchSize"]
                while min(workers[engine].measure(phase, size)["elapsedMs"] for engine in order(0)) < counts["minimumBatchMs"]:
                    size *= 2
                for i in range(counts["warmupBatches"]):
                    for engine in order(i):
                        workers[engine].measure(phase, size)
                samples = {"python": [], "csharp": []}
                for i in range(counts["measuredBatches"]):
                    for engine in order(i):
                        samples[engine].append(workers[engine].measure(phase, size)["elapsedMs"] / size)
                warm[phase] = dict(iterationsPerBatch=size, **summarize(samples))

    report = dict(scenario=f"S02.01-{side}" if side else "SOL-014", pythonCommit=ORACLE_SHA, inputSha256=sha256(fixture),
                  expectedSha256=sha256(expected_path), runtimes=runtimes, configuration=configuration,
                  machine=dict(os=platform.platform(), processor=platform.processor(), logicalCpuCount=os.cpu_count()),
                  protocol=counts, warm=warm, cold={phase: summarize(s) for phase, s in cold.items()},
                  interpretation="The pinned Python engine also computes additional risk metrics. Cold process time includes the runner.")
    write_json(output, report)
    print(f"Report: {output}")
    for label, measurements in (("warm", report["warm"]), ("cold", report["cold"])):
        for phase, sample in measurements.items():
            p, c = (sample["timings"][engine]["medianMs"] for engine in ("python", "csharp"))
            print(f"{label:4s} {phase:10s} Python {p:8.4f} ms | C# {c:8.4f} ms | {sample['pythonOverCsharp']:.3f}x")


if __name__ == "__main__":
    if len(sys.argv) == 4 and sys.argv[1] == "worker":
        python_worker(Path(sys.argv[2]), Path(sys.argv[3]))
    else:
        parser = argparse.ArgumentParser(description=__doc__)
        parser.add_argument("--assembly", type=Path, required=True)
        parser.add_argument("--out", type=Path, required=True)
        parser.add_argument("--side", choices=["LONG", "SHORT"], help="Run S02.01 instead of SOL-014")
        args = parser.parse_args()
        benchmark(args.assembly, args.out, args.side)
