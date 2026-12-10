"""Build offline S02.02 inputs and expectations from the pinned simulator."""

import argparse
from copy import deepcopy
import json
from pathlib import Path
import shutil
import tempfile

from s01_replay import MINUTE, ORACLE_SHA, extract_oracle, read_json, sha256, use_oracle, write_json


ARCHIVES = (
    "1cb9f362c1645a48ba1181bedf630f5bfada4b31d180c2dea8827acd482e8388",
    "4ee92a118fc521463074981476d350a73edf27be94568e82a74481d2d7d55e75",
    "e46f8c1a1baf9bf63eb915f44faa76c0239634b44e3f30e11fde6c6bf318c421",
)


def oracle(path):
    extract_oracle(path)
    use_oracle(path)
    from simulator import data
    data.read_cache = lambda *args: None
    data.write_cache = lambda *args: None
    return data


def slice_window(data, config, loaded):
    rows, marks, funding, instrument, _, _ = loaded
    start, end = (config["period"][key] for key in ("start_ms", "end_ms"))
    first = (start - rows[0][0]) // MINUTE
    last = first + (end - start) // MINUTE
    coverage = data.funding_coverage(funding, instrument, start, end)
    return [row[:5] for row in rows[first:last]], marks[first:last], coverage


def snapshot(data, config, directory, loaded=None):
    if loaded is None:
        loaded = data.load_data(config, directory)
    rows, marks, funding, instrument, warm, evidence = loaded
    trade, mark, coverage = slice_window(data, config, loaded)

    def candle(row):
        return dict(zip(("startMs", "open", "high", "low", "close"), row))

    def bar(row):
        return dict(prices=candle(row), volume=row[5], turnover=row[6])

    sources = {Path(key).relative_to(directory.resolve()).as_posix(): digest for key, digest in evidence.items()}
    return dict(instrument=instrument, sources=sources, funding=dict(sorted(funding.items())),
                warm={key: list(map(bar, bars)) for key, bars in warm.items()},
                window=dict(trade=list(map(bar, rows)), mark=list(map(candle, marks)),
                            executionTrade=list(map(candle, trade)), executionMark=list(map(candle, mark)),
                            coverage=dict(status=coverage["status"], observed=coverage["observed"],
                                          expected=coverage.get("expected"), missing=coverage.get("missing"),
                                          offCadence=coverage.get("off_cadence"))))


def small(directory):
    market = dict(symbol="TESTUSDT", contractType="LinearPerpetual", settleCoin="USDT")

    def source(name, value):
        path = directory / name
        write_json(path, value)
        return dict(path=name, sha256=sha256(path))

    instrument = dict(**market, fundingInterval="2", priceFilter=dict(tickSize="0.01"),
                      lotSizeFilter=dict(qtyStep="0.01", minOrderQty="0.01", minNotionalValue="1"))
    rows = [[i * MINUTE, 100, 102, 98, 101, 1.25, 125] for i in range(6)]
    page = dict(retCode=0, result=dict(symbol="TESTUSDT", category="linear",
                                     list=[list(map(str, row)) for row in reversed(rows[:4])]))
    rates = [dict(symbol="TESTUSDT", fundingRateTimestamp=str(i * MINUTE), fundingRate=rate)
             for i, rate in [(2, "0"), (2, "0.0"), (4, "-0.0001")]]
    warm = [[i * MINUTE, 100, 103 + i, 90 + i, 99, 1.1, 111] for i in range(-3, 1)]
    data = dict(source_interval_minutes=1, instrument=source("instrument.json", [instrument]),
                trade=[source("page.json", page), source("trade.json", rows[3:])],
                mark=[source("mark.json", [row[:5] for row in rows])],
                funding=[source("rates.json", rates)],
                warm={"2": dict(source("warm.json", warm[::-1]), source_interval_minutes=1)})
    config = dict(market=market, period=dict(start_ms=2 * MINUTE, end_ms=5 * MINUTE), data=data)
    versioned = deepcopy(config)
    versioned["schema_version"] = 1
    versioned["data"]["minute_start_ms"] = MINUTE
    return config, versioned


def archives(root, directory):
    found = {}
    for path in root.rglob("manifest.json"):
        digest = sha256(path)
        if digest in ARCHIVES:
            found[digest] = path
    if len(found) != 3:
        raise ValueError("NEEDS_DATA: missing pinned archive manifests")
    configs = []
    for label, digest in zip("ABC", ARCHIVES):
        path = found[digest]
        config = read_json(path)
        ds = config["data"]
        for spec in [ds["instrument"], *ds["trade"], *ds["mark"], *ds["funding"]]:
            origin = path.parent / spec["path"]
            if not origin.is_file():
                raise ValueError(f"NEEDS_DATA: {label}/{origin.name}")
            if sha256(origin) != spec["sha256"]:
                raise ValueError(f"UNVERIFIED: {label}/{origin.name}")
            if spec is ds["instrument"] and label != "A":
                continue
            spec["path"] = f"{label}/{origin.name}"
            target = directory / spec["path"]
            target.parent.mkdir(exist_ok=True)
            shutil.copyfile(origin, target)
        configs.append(config)
    full = deepcopy(configs[0])
    full["period"]["end_ms"] = configs[2]["period"]["end_ms"]
    for key in ("trade", "mark", "funding"):
        full["data"][key] = [spec for c in configs for spec in c["data"][key]]
    inner = deepcopy(full)
    inner["period"] = configs[1]["period"]
    inner["schema_version"] = 1
    inner["data"]["minute_start_ms"] = 1796245140000
    return full, inner


def generate(data, directory, root=None):
    directory.mkdir(parents=True, exist_ok=True)
    configs = archives(root, directory) if root else small(directory)
    hashes = {}
    for label, config in zip(("full", "inner"), configs):
        result = snapshot(data, config, directory)
        if root and (len(result["sources"]) != 14 or sum((directory / key).stat().st_size
                                                         for key in result["sources"]) != 486510):
            raise ValueError("UNVERIFIED: archive inventory changed")
        hashes.update(result["sources"])
        for name, value in [(label, config), (label + "-expected", result)]:
            path = directory / (name + ".json")
            write_json(path, value)
            hashes[path.name] = sha256(path)
    write_json(directory / "hashes.json", dict(pythonCommit=ORACLE_SHA, fixtureSha256=hashes))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--archives", type=Path)
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as checkout:
        generate(oracle(Path(checkout)), args.out, args.archives)
