"""Freeze closed candles and base indicators with the pinned Python simulator."""

import argparse
import json
from pathlib import Path
import tempfile

from history_fixture import oracle
from money_replay import ArchiveEvidenceError, verify_archive
from s01_replay import MINUTE, ORACLE_SHA, read_json, sha256, write_json


INTERVALS = (1, 5, 15, 60)
SPLIT = 1796180400000
COUNTS = {1: 3943, 5: 788, 15: 262, 60: 65}
WARM_COUNTS = {1: 722, 5: 145, 15: 49, 60: 13}
KINDS = {
    "Constant": "Constant",
    "Candle": "Candle",
    "ExponentialMovingAverage": "Exponential Moving Average",
    "RelativeStrengthIndex": "Relative Strength Index",
    "MoneyFlowIndex": "Money Flow Index",
    "MacdTrend": "MACD (Trend)",
    "ParabolicSar": "Parabolic SAR",
}
FIRST = dict(ExponentialMovingAverage=19, RelativeStrengthIndex=14, MoneyFlowIndex=13, MacdTrend=33,
             ParabolicSar=1, Candle=0)


def bars_json(rows):
    return [dict(prices=dict(zip(("startMs", "open", "high", "low", "close"), row[:5], strict=True)),
                 volume=row[5], turnover=row[6]) for row in rows]


def base_specs(interval, ema=20, momentum=14, fast=12, slow=26, signal=9):
    def spec(kind, **params):
        return dict(kind=kind, intervalMinutes=interval, **params)
    return [
        *(spec("Candle", field=field) for field in ("Open", "High", "Low", "Close", "Volume", "Turnover")),
        spec("ExponentialMovingAverage", period=ema),
        spec("RelativeStrengthIndex", period=momentum),
        spec("MoneyFlowIndex", period=momentum),
        spec("MacdTrend", fast=fast, slow=slow, period=signal),
        spec("ParabolicSar", start=.02, increment=.02, maximum=.2),
    ]


def argument(spec):
    kind = spec["kind"]
    if kind == "Constant":
        return dict(name=KINDS[kind], value=spec["constant"])
    result = dict(name=KINDS[kind], method="closed", tf=spec["intervalMinutes"])
    if kind == "Candle":
        result["source"] = spec.get("field", "Close").upper()
    result.update({k: spec[k] for k in ("period", "fast", "slow", "start", "increment", "maximum") if k in spec})
    return result


def normalized(rows, warm, intervals, specs, queries):
    return dict(rows=bars_json(rows), warm={str(tf): bars_json(data) for tf, data in warm.items()},
                intervals=list(intervals), specs=specs,
                queries=[dict(timeMs=time, shift=shift) for time, shift in queries])


def prepare(payload):
    def rows(values):
        return [[item["prices"]["startMs"], *(float(item["prices"][key]) for key in ("open", "high", "low", "close")),
                 float(item["volume"]), float(item["turnover"])] for item in values]
    return (rows(payload["rows"]), {int(tf): rows(values) for tf, values in payload["warm"].items()},
            tuple(payload["intervals"]), tuple(argument(spec) for spec in payload["specs"]),
            tuple((query["timeMs"], query["shift"]) for query in payload["queries"]))


def evaluate(prepared):
    from simulator.signals import ClosedSeries

    rows, warm, intervals, specs, queries = prepared
    source = ClosedSeries(rows, warm)
    candles = {str(tf): source.candles(tf) for tf in intervals}
    series = []
    for arg in specs:
        ends, values = ([], []) if arg["name"] == "Constant" else source.series(arg)
        samples = [source.at(dict(arg, shift=shift), time) for time, shift in queries]
        series.append(dict(closeTimes=ends, values=values, samples=samples))
    return dict(candles=candles, series=series)


def projection(result):
    return dict(series=result["series"], candles={tf: bars_json(bars) for tf, bars in result["candles"].items()})


def synthetic():
    def plain(values):
        return [[i * MINUTE, p, p, p, p, 1, p] for i, p in enumerate(values)]

    queries = ((-1, 0), (MINUTE - 1, 0), (MINUTE, 0), (MINUTE + 1, 0), (2 * MINUTE, 1),
               (3 * MINUTE, 5), (5 * MINUTE + 1, 1), (12 * MINUTE, 0))
    constant = dict(kind="Constant", constant=7.25)
    specs = [*base_specs(1, ema=3, momentum=3, fast=2, slow=3, signal=2), constant]
    yield "known-seeds", normalized(plain([10, 11, 10, 12, 13, 12]), {}, (1,), specs, queries)
    yield "flat-period-one", normalized(plain([100] * 4), {}, (1,),
                                       base_specs(1, ema=1, momentum=1, fast=1, slow=1, signal=1), queries)
    yield "short-series", normalized(plain([100]), {}, (1,), specs, queries)
    yield "macd-fast-longer", normalized(plain([10, 11, 13, 10, 8, 15]), {}, (1,),
        [dict(kind="MacdTrend", intervalMinutes=1, fast=5, slow=1, period=2)], queries)
    yield "constant-without-candles", normalized([], {}, (), [constant], queries)

    for name, changes in (("sar-reversals", [(p + 1, p - 1, p) for p in (10, 12, 13, 9, 8, 15)]),
                          ("sar-down-to-up", [(10, 8, 9), (9, 7, 8), (11, 6, 8)]),
                          ("sar-up-to-down", [(12, 10, 11), (13, 11, 12), (14, 9, 12)])):
        rows = [[i * MINUTE, close, high, low, close, 1, close]
                for i, (high, low, close) in enumerate(changes)]
        yield name, normalized(rows, {}, (1,), [specs[-2]], queries)

    for name, changes in (("mfi-equal-hlc", [(77.94, 77.53, 77.57), (77.89, 77.51, 77.64), (77.94, 77.53, 77.57)]),
                          ("mfi-micro", [(p,p,p) for p in (.00001234, .00001235, .00001234)]),
                          ("mfi-extreme-scale", [(p,p,p) for p in (1e-30, 2e-30, 1e-30)]),
                          ("mfi-28-digit-rounding", [(1e15, 1e-12, 3e-12), (1e15, 1e-12, 3.1e-12)])):
        rows = [[i * MINUTE, close, high, low, close, 1, 0]
                for i, (high, low, close) in enumerate(changes)]
        yield name, normalized(rows, {}, (1,), [dict(kind="MoneyFlowIndex", intervalMinutes=1, period=2)], queries)

    lead = [[i * MINUTE, 100+i, 101+i, 99+i, 100+i, i+1.25, 100+i] for i in range(10)]
    from simulator.indicators import aggregate
    warm = {tf: aggregate(lead[:4+tf], tf) + [[40*MINUTE, 1, 1, 1, 1, 1, 1]] for tf in (1, 2)}
    yield "warm-overlap-and-future", normalized(lead[4:], warm, (1, 2),
        [*base_specs(2, ema=2, momentum=2, fast=2, slow=3, signal=1), constant], queries)


def historical(data, archive):
    from simulator.indicators import aggregate

    verify_archive(archive, "hashes.json", ["full.json"])
    config = read_json(archive / "full.json")
    rows, _, _, _, _, evidence = data.load_data(config, archive)
    sources = {Path(path).relative_to(archive).as_posix(): dict(sha256=digest, bytes=Path(path).stat().st_size)
               for path, digest in evidence.items()}
    if len(sources) != 14 or sum(item["bytes"] for item in sources.values()) != 486510:
        raise ArchiveEvidenceError("UNVERIFIED: unexpected source inventory")
    tail = [row for row in rows if row[0] >= SPLIT]
    warm = {tf: aggregate([row for row in rows if row[0] < SPLIT + tf*MINUTE], tf) for tf in INTERVALS}
    if (len(rows), len(tail)) != (3943, 3222) or {tf: len(bars) for tf, bars in warm.items()} != WARM_COUNTS:
        raise ArchiveEvidenceError("UNVERIFIED: unexpected continuous or split history")
    specs = [spec for tf in INTERVALS for spec in base_specs(tf)] + [dict(kind="Constant", constant=12.5)]
    first, last = rows[0][0], rows[-1][0]
    queries = [(first, 0), (first+MINUTE-1, 0), (first+MINUTE, 0), (SPLIT-1, 1), (SPLIT, 0),
               (SPLIT+15*MINUTE+1, 2), (last, 0), (last+MINUTE, 2)]
    cases = dict(continuous=normalized(rows, {}, INTERVALS, specs, queries),
                 split=normalized(tail, warm, INTERVALS, specs, queries))
    return sources, cases


def check_prefix(prepared, full):
    rows, warm, intervals, specs, queries = prepared
    cutoff = rows[-40][0]
    early_queries = tuple(query for query in queries if query[0] <= cutoff)
    prefix = evaluate((rows[:-40], warm, intervals, specs, early_queries))
    for tf, candles in full["candles"].items():
        assert prefix["candles"][tf] == [bar for bar in candles if bar[0] + int(tf)*MINUTE <= cutoff]
    for short, longer in zip(prefix["series"], full["series"], strict=True):
        length = sum(t <= cutoff for t in longer["closeTimes"])
        assert short["closeTimes"] == longer["closeTimes"][:length] and short["values"] == longer["values"][:length]
        assert short["samples"] == [sample for query, sample in zip(queries, longer["samples"], strict=True)
                                     if query[0] <= cutoff]


def generate(target, data, archive):
    from simulator.indicators import aggregate

    target.mkdir(parents=True, exist_ok=True)
    hashes, sources = {}, {}
    if archive is None:
        path = target / "small.json"
        cases = [dict(name=name, input=value, expected=projection(evaluate(prepare(value))))
                 for name, value in synthetic()]
        path.write_text("[\n" + ",\n".join(json.dumps(case, allow_nan=False) for case in cases) + "\n]\n",
                        encoding="utf-8", newline="\n")
        hashes[path.name] = sha256(path)
        # Match the irregular source-interval case from the pinned Python tests.
        minutes = [2, 4, 6, 10, 12, 14, 16, 17, 18, 20, 22, 24, 26]
        volumes, turnovers = {18: 1e16, 20: 1., 22: 1.}, {18: .1, 20: .2, 22: .3}
        rows = [[minute * MINUTE, 100 + minute, 101 + minute, 99 + minute, 100 + minute,
                 volumes.get(minute, 1.), turnovers.get(minute, 1.)] for minute in minutes]
        path = target / "aggregate.json"
        write_json(path, dict(rows=bars_json(rows), expected=bars_json(aggregate(rows, 6, source_minutes=2))))
        hashes[path.name] = sha256(path)
    else:
        sources, cases = historical(data, archive)
        reference = None
        for label, value in cases.items():
            prepared = prepare(value)
            output = evaluate(prepared)
            if {int(tf): len(bars) for tf, bars in output["candles"].items()} != COUNTS:
                raise ArchiveEvidenceError(f"UNVERIFIED: unexpected candle count in {label}")
            for spec, result in zip(value["specs"], output["series"], strict=True):
                if spec["kind"] != "Constant" and next((i for i,v in enumerate(result["values"]) if v is not None),
                                                       -1) != FIRST[spec["kind"]]:
                    raise ArchiveEvidenceError(f"UNVERIFIED: unexpected initialization for {spec}")
            if reference is not None and output != reference:
                raise ArchiveEvidenceError("UNVERIFIED: continuous and split inputs differ")
            reference = output
            check_prefix(prepared, output)
            for name, payload in ((label, value), (label + "-expected", projection(output))):
                path = target / (name + ".json")
                write_json(path, payload)
                hashes[path.name] = sha256(path)
    write_json(target / "manifest.json", dict(pythonCommit=ORACLE_SHA, fixtureSha256=hashes, sources=sources))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--archive", type=Path)
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as checkout:
        try:
            generate(args.out, oracle(Path(checkout)), args.archive.resolve() if args.archive else None)
        except ArchiveEvidenceError as error:
            raise SystemExit(str(error)) from error
        except FileNotFoundError as error:
            if args.archive is None:
                raise
            raise SystemExit(f"NEEDS_DATA: {Path(error.filename).name if error.filename else 'archive input'}") from error
        except (ValueError, OSError, ArithmeticError, TypeError, KeyError) as error:
            if args.archive is None:
                raise
            raise SystemExit(f"UNVERIFIED: {error}") from error
