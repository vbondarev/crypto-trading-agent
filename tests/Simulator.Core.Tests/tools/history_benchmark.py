"""Measure S02.02 with the S01 worker protocol. Requires generated A-C fixtures."""

import argparse
from contextlib import ExitStack
import hashlib
import json
import os
from pathlib import Path
import platform
import subprocess
import sys
import tempfile
from time import perf_counter_ns

from history_fixture import slice_window, snapshot
from s01_benchmark import Worker, milliseconds, order, summarize, RESULT_PREFIX
from s01_replay import ORACLE_SHA, extract_oracle, read_json, sha256, use_oracle, write_json


def worker(oracle, root):
    use_oracle(oracle)
    from simulator import data
    data.read_cache = lambda *args: None
    data.write_cache = lambda *args: None
    original_source, original_location = data.read_source, data.cache_location

    def full():
        config = read_json(root / "full.json")
        loaded = data.load_data(config, root)
        return loaded, slice_window(data, config, loaded)

    def read():
        result = {}
        for name, digest in sources.items():
            payload = (root / name).read_bytes()
            if hashlib.sha256(payload).hexdigest() != digest:
                raise ValueError(name)
            result[name] = payload
        return result

    def memory_source(spec, directory, evidence, *, market):
        name = spec["path"]
        evidence[str(directory / name)] = spec["sha256"]
        obj = json.loads(files[name])
        if isinstance(obj, dict):
            result = obj["result"]
            if (obj["retCode"] != 0 or result.get("symbol", market["symbol"]) != market["symbol"]
                    or result.get("category", "linear") != "linear"):
                raise ValueError(name)
            return result["list"]
        return obj

    def parse():
        data.read_source = memory_source
        data.cache_location = lambda *args: (None, None)
        try:
            return data.load_data(config, root)
        finally:
            data.read_source, data.cache_location = original_source, original_location

    reference = None
    for line in sys.stdin:
        request = json.loads(line)
        phase = request["phase"]
        if phase == "cold":
            reference = full()
            reply = dict(runtime=platform.python_version(), count=len(reference[1][0]))
        elif phase == "verify":
            config = read_json(root / "full.json")
            expected = read_json(root / "full-expected.json")
            sources = expected["sources"]
            files = read()
            reference = reference or full()
            loaded, window = reference
            parsed = parse()
            if (parsed != loaded or slice_window(data, config, parsed) != window or
                    json.loads(json.dumps(snapshot(data, config, root, loaded))) != expected):
                raise ValueError("Split phases or full load differ from reference")
            reply = dict(verified=True)
        else:
            operation = dict(read=read, parse=parse, full=full,
                             window=lambda: slice_window(data, config, loaded))[phase]
            start = perf_counter_ns()
            for _ in range(request["iterations"]):
                last = operation()
            reply = dict(elapsedMs=milliseconds(start, perf_counter_ns()))
            del last
        print(RESULT_PREFIX + json.dumps(reply), flush=True)


def benchmark(root, assembly, output):
    hashes = read_json(root / "hashes.json")
    if hashes["pythonCommit"] != ORACLE_SHA:
        raise ValueError("Unexpected Python revision")
    for name, digest in hashes["fixtureSha256"].items():
        if sha256(root / name) != digest:
            raise ValueError(name)
    sizes = {name: (root / name).stat().st_size for name in read_json(root / "full-expected.json")["sources"]}
    if len(sizes) != 14 or sum(sizes.values()) != 486510:
        raise ValueError("Expected combined A-C sources")
    env = dict(os.environ, SIMULATOR_HISTORY_ARCHIVE=str(root), SIMULATOR_HISTORY_TIMING="1",
               PYTHONDONTWRITEBYTECODE="1", DOTNET_CLI_TELEMETRY_OPTOUT="1", TESTINGPLATFORM_TELEMETRY_OPTOUT="1")
    runtimes, phases = {}, {}
    with tempfile.TemporaryDirectory() as temp:
        extract_oracle(Path(temp))
        commands = dict(python=[sys.executable, str(Path(__file__).resolve()), "worker", temp, str(root)],
                        csharp=["dotnet", str(assembly.resolve()), "-method", "Simulator.Core.Tests.HistoryTimingTests.Measure"])
        cold = {engine: [] for engine in commands}
        for i in range(5):
            for engine in order(i):
                start = perf_counter_ns()
                with Worker(commands[engine], env) as child:
                    result = child.measure("cold")
                    cold[engine].append(milliseconds(start, perf_counter_ns()))
                    if result["count"] != 3942 or not child.measure("verify")["verified"]:
                        raise ValueError(engine)
                    runtimes[engine] = result["runtime"]
        phases["process"] = summarize(cold)
        with ExitStack() as stack:
            children = {key: stack.enter_context(Worker(cmd, env)) for key, cmd in commands.items()}
            for child in children.values():
                if not child.measure("verify")["verified"]:
                    raise ValueError("Unverified input")
            for phase in ("read", "parse", "window", "full"):
                size = 100
                while min([children[k].measure(phase, size)["elapsedMs"] for k in order(0)]) < 10:
                    size *= 2
                samples = {engine: [] for engine in commands}
                for i in range(25):
                    for engine in order(i):
                        elapsed = children[engine].measure(phase, size)["elapsedMs"]
                        if i >= 5:
                            samples[engine].append(elapsed / size)
                phases[phase] = dict(batchSize=size, **summarize(samples))
                print(phase, phases[phase]["timings"], flush=True)
    write_json(output, dict(head=subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip(),
                            versions=runtimes, configuration="Release", hashes=hashes, sizes=sizes, phases=phases))


if __name__ == "__main__":
    if sys.argv[1:2] == ["worker"]:
        worker(Path(sys.argv[2]), Path(sys.argv[3]))
    else:
        parser = argparse.ArgumentParser(description=__doc__)
        parser.add_argument("--archive", type=Path, required=True)
        parser.add_argument("--assembly", type=Path, required=True)
        parser.add_argument("--out", type=Path, required=True)
        args = parser.parse_args()
        benchmark(args.archive.resolve(), args.assembly, args.out)
