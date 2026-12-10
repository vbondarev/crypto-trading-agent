"""Measure single, batch and disk replay paths on pinned SOLUSDT evidence."""

import argparse
import json
import os
from pathlib import Path
import platform
import subprocess
import sys
import tempfile
from time import perf_counter_ns

import schedule_replay
from history_fixture import slice_window, snapshot
from money_benchmark import environment, measure_replay, summary, verify_source_inventory
from money_replay import verify_archive
from s01_benchmark import RESULT_PREFIX, milliseconds, verify
from s01_replay import ORACLE_SHA, ROOT, epoch, extract_oracle, read_json, sha256, use_oracle, write_json

LABELS = ("union", "per-group", "legacy")


def replay_worker(root, labels):
    from simulator.run import PreparedReplay, replay_prepared

    archive_cases = schedule_replay.read_archive_cases(root, [label + ".json" for label in labels])
    cases = [schedule_replay.decode(case) for case in archive_cases]
    first = cases[0]
    data = first["prepared"][0]
    common = first["rows"], first["warm"], data[1:]
    for item in cases:
        if common != (item["rows"], item["warm"], item["prepared"][0][1:]):
            raise ValueError("Historical inputs differ between strategies")
    extra = len(first["rows"]) - len(data[0])
    marks = [row[:5] for row in first["rows"][:extra]] + data[1]

    class Observed(PreparedReplay):
        def __init__(self, source, count_cache):
            super().__init__(source, marks, data[2], data[3])
            self.count_cache = count_cache
            self.events = []
            self.hits = self.misses = self.evictions = 0

        def signal_events(self, groups, start, end, schedule, *, legacy_tf=None, group_schedules=None, coverage=None):
            if self.count_cache:
                key = json.dumps((groups, start, end, schedule, legacy_tf, group_schedules),
                                 sort_keys=True, separators=(",", ":"))
                if key in self._signal_cache:
                    self.hits += 1
                else:
                    self.misses += 1
                    self.evictions += len(self._signal_cache) == self._SIGNAL_CACHE_SIZE
            events = super().signal_events(groups, start, end, schedule, legacy_tf=legacy_tf,
                                           group_schedules=group_schedules, coverage=coverage)
            self.events.append(dict(events=sorted(events), coverage=coverage.copy()))
            return events

        def statistics(self):
            return dict(count=len(self._signal_cache), hits=self.hits, misses=self.misses, evictions=self.evictions)

    def prepare(observed=False, *, count_cache=False):
        source = first["source_type"](first["rows"], first["warm"])
        return Observed(source, count_cache) if observed else PreparedReplay(source, marks, data[2], data[3])

    def run(prepared):
        outputs = []
        for item in cases:
            stages = None
            if isinstance(prepared, Observed):
                prepared.events.clear()
            minutes = []
            result, trades, _, _ = replay_prepared(item["config"], prepared, schedule=item["override"],
                                                    on_minute=lambda *point: minutes.append(point))
            if isinstance(prepared, Observed):
                stages = dict(zip(schedule_replay.stages_for(item["config"]), prepared.events, strict=True))
            outputs.append((result, trades, minutes, stages))
        return outputs

    def project(out):
        result, trades, minutes, stages = out
        return dict(count=len(minutes), closed=len(trades), totalNet=result["total_net"],
                    funding=result["funding"], finalBudget=result["budget_final"],
                    stages={label: stage["events"] for label, stage in stages.items()})

    def check(outputs):
        for label, (actual, trades, minutes, stages) in zip(labels, outputs, strict=True):
            expected = read_json(root / f"{label}-expected.json")
            series = expected["replay"]["series"]
            verify(stages, expected["schedule"])
            verify(project((actual, trades, minutes, stages)), projection(expected))
            fields = ("timeMs", "equity", "realized", "quantity", "markPrice")
            verify([list(point) for point in minutes], [[row[key] for key in fields] for row in series["minutes"]])
            verify([[epoch(row["entry_utc"]), epoch(row["exit_utc"]), row["exit_reason"], row["quantity"],
                     row["net"], row["funding"]] for row in trades],
                   [[row[key] for key in ("entryMs", "exitMs", "reason", "quantity", "net", "funding")]
                    for row in series["trades"]])

    prepared = None
    observed = prepare(observed=True)
    cold = run(observed)
    for line in sys.stdin:
        request = json.loads(line)
        phase = request["phase"]
        if phase == "cold":
            reply = dict(runtime=platform.python_version(), result=list(map(project, cold)))
        elif phase == "verify":
            check(cold)
            check(run(observed))
            reply = dict(verified=True)
        elif phase == "cache":
            cache = prepare(observed=True, count_cache=True)
            run(cache)
            first_batch = cache.statistics()
            run(cache)
            reply = dict(firstBatch=first_batch, afterRepeat=cache.statistics())
        else:
            if phase == "replay" and prepared is None:
                prepared = prepare()
            operation = dict(prepare=prepare, replay=lambda: run(prepared), full=lambda: run(prepare()))[phase]
            reply = measure(operation, request["iterations"])
        print(RESULT_PREFIX + json.dumps(reply), flush=True)


def disk_worker(root):
    from simulator import data

    cache = Path(os.environ["SIMULATOR_REUSE_CACHE"])
    location, read_cache, write_cache = data.cache_location, data.read_cache, data.write_cache

    def cache_location(*args):
        path, key = location(*args)
        return cache / path.name, key

    data.cache_location = cache_location
    path = root / "full.json"

    def load():
        config = read_json(path)
        loaded = data.load_data(config, root)
        return loaded, slice_window(data, config, loaded)

    def read():
        data.read_cache = lambda *args: None
        data.write_cache = lambda *args: None
        try:
            return load()
        finally:
            data.read_cache, data.write_cache = read_cache, write_cache

    baseline = read()
    for line in sys.stdin:
        request = json.loads(line)
        phase = request["phase"]
        if phase == "cold":
            loaded, (trade, _, _) = baseline
            reply = dict(runtime=platform.python_version(), result=dict(count=len(trade), funding=len(loaded[2])))
        elif phase == "verify":
            load()

            def unexpected_cache_miss(*args):
                raise ValueError("Disk benchmark missed the validated candle cache")

            data.write_cache = unexpected_cache_miss
            cached = load()
            data.write_cache = write_cache
            if cached != baseline or len(cached[0][-1]) != 14:
                raise ValueError("The disk benchmark did not verify all 14 inputs")
            verify(json.loads(json.dumps(snapshot(data, read_json(path), root, cached[0]))),
                   read_json(root / "full-expected.json"))
            reply = dict(verified=True)
        else:
            reply = measure({"read": read, "hit": load}[phase], request["iterations"])
        print(RESULT_PREFIX + json.dumps(reply), flush=True)


def measure(operation, iterations):
    start = perf_counter_ns()
    for _ in range(iterations):
        last = operation()
    elapsed = milliseconds(start, perf_counter_ns())
    del last
    return dict(elapsedMs=elapsed)


def projection(expected):
    return dict(summary(expected["replay"]["series"]),
                stages={label: stage["events"] for label, stage in expected["schedule"].items()})


def benchmark(history, schedules, assembly, output):
    history_hashes = verify_archive(history, "hashes.json", ["full.json", "full-expected.json"])
    schedule_hashes = verify_archive(schedules, "manifest.json",
                                    [label + suffix for label in LABELS for suffix in (".json", "-expected.json")])
    config = read_json(history / "full.json")
    data = config["data"]
    specs = [data["instrument"], *data["trade"], *data["mark"], *data["funding"], *data["warm"].values()]
    inventory = {spec["path"]: dict(bytes=(history / spec["path"]).stat().st_size, sha256=spec["sha256"]) for spec in specs}
    verify_source_inventory(dict(sources=inventory))
    for relative, item in inventory.items():
        if sha256(history / relative) != item["sha256"]:
            raise ValueError(f"{relative}: unexpected digest")
    outcomes = {}
    with tempfile.TemporaryDirectory() as work:
        work = Path(work)
        extract_oracle(work)
        for scenario in ("union", "batch", "disk"):
            disk = scenario == "disk"
            labels = LABELS[:1] if scenario == "union" else LABELS
            commands = {
                "python": [sys.executable, str(Path(__file__).resolve()), "worker", str(work),
                           str(history if disk else schedules), scenario],
                "csharp": ["dotnet", str(assembly), "-method", "Simulator.Core.Tests.ReplayReuseTimingTests.Measure"],
            }
            env = dict(environment(), SIMULATOR_REUSE_TIMING="1", SIMULATOR_REUSE_SCENARIO=scenario,
                       SIMULATOR_HISTORY_ARCHIVE=str(history), SIMULATOR_SCHEDULE_ARCHIVE=str(schedules))
            env["SIMULATOR_REUSE_CACHE"] = str(work / "cache")
            reference = (dict(count=3942, funding=9) if disk else
                         [projection(read_json(schedules / f"{label}-expected.json")) for label in labels])
            measured = measure_replay(commands, env, reference, scenario, initial_batch=1,
                                      operations=("read", "hit") if disk else ("prepare", "replay", "full"),
                                      observe=None if disk else "cache")
            for phase, results in measured["phases"].items():
                results["operationsPerSecond"] = {
                    lang: 1000 / stats["medianMs"] for lang, stats in results["timings"].items()
                }
            outcomes[scenario] = measured
    head = subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=ROOT, text=True).strip()
    write_json(output, dict(pythonCommit=ORACLE_SHA, csharpCommit=head, assemblySha256=sha256(assembly),
                           history=history_hashes, schedules=schedule_hashes,
                           sources=inventory, machine=dict(os=platform.platform(), cpuCount=os.cpu_count()),
                           protocol=dict(cold=5, warmup=5, measured=20), outcomes=outcomes))


if __name__ == "__main__":
    if len(sys.argv) == 5 and sys.argv[1] == "worker":
        _, _, checkout, root, scenario = sys.argv
        use_oracle(Path(checkout))
        if scenario == "disk":
            disk_worker(Path(root))
        else:
            replay_worker(Path(root), LABELS[:1] if scenario == "union" else LABELS)
    else:
        parser = argparse.ArgumentParser(description=__doc__)
        parser.add_argument("--history", required=True, type=Path)
        parser.add_argument("--schedules", required=True, type=Path)
        parser.add_argument("--assembly", required=True, type=Path)
        parser.add_argument("--out", required=True, type=Path)
        args = parser.parse_args()
        benchmark(args.history, args.schedules, args.assembly, args.out)
