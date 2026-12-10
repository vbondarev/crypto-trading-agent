"""Freeze the closed research catalog and its signals with the pinned Python simulator."""

import argparse
import json
from pathlib import Path
import tempfile

from history_fixture import oracle
from s01_replay import MINUTE, ORACLE_SHA, epoch, sha256, write_json
from series_replay import SPLIT, bars_json, historical


FAMILIES = {
    "trend": "SuperTrend",
    "oscillators": "Stochastic RSI (%D)",
    "channels": "Turtle Zone (Upper)",
    "volume": "Relative Volume (Previous Median)",
    "calendar": "Day of the Week",
    "shifted": "Ichimoku Lagging Span",
}
OVERRIDES = dict(period=3, fast=2, slow=5, k=1.75, smoothing=4, offset=.25, sigma=4.5,
                 smooth_k=2, smooth_d=4, rsi_period=5, stoch_period=6, atr_period=4, rsi_length=5,
                 up_down_length=4, roc_length=7, conversion_period=4, base_period=8, lag_shift=4,
                 inner_amp=3.25)
CASES = ("continuous-5m", "split-15m")


def specs(interval, overrides=False):
    from simulator.research_indicators import INDICATORS

    result = []
    for name, (_, defaults) in sorted(INDICATORS.items()):
        result.append(dict(name=name, tf=interval, method="closed"))
        if overrides:
            for key, default in defaults.items():
                value = OVERRIDES[key]
                if key == "offset" and type(default) is int:
                    value = 2
                result.append(dict(name=name, tf=interval, method="closed", **{key: value}))
            if "atr_period" in defaults:
                result.append(dict(name=name, tf=interval, method="closed", atr_period=None))
    return result


def decode(case):
    def bars(rows):
        return [[item["prices"][key] for key in ("startMs", "open", "high", "low", "close")]
                + [item["volume"], item["turnover"]] for item in rows]
    return bars(case["rows"]), {int(key): bars(rows) for key, rows in case["warm"].items()}


def build_series(prepared, arguments):
    from simulator.signals import ClosedSeries

    source = ClosedSeries(*prepared)
    for argument in arguments:
        source.series(argument)
    return source


def schedule(source, signals, start, end):
    from simulator.signals import signal_events

    result = {}
    for family, spec in signals.items():
        coverage = {}
        events = signal_events([[spec]], source, start + 1, end, coverage=coverage)
        result[family] = dict(events=events, coverage=coverage)
    return result


def freeze_signals(signals):
    return {family: dict(stage, events=sorted(stage["events"])) for family, stage in signals.items()}


def signal_filters(source, arguments):
    named = {arg["name"]: arg for arg in arguments if len(arg) == 3}
    filters = {}
    for family, name in FAMILIES.items():
        argument = named[name]
        values = sorted({value for value in source.series(argument)[1] if value is not None})
        if len(values) > 1:
            low, high = max(zip(values, values[1:]), key=lambda pair: pair[1] - pair[0])
            threshold = (low + high) / 2
        else:
            threshold = values[0] - 1
        left = dict(argument, shift=1) if family == "shifted" else argument
        filters[family] = dict(left=left, operator="gt", right=dict(name="Constant", value=threshold))
    return filters


def create_case(name, rows, warm, interval, *, include_overrides=False, signals=False, start=None):
    arguments = specs(interval, include_overrides)
    source = build_series((rows, warm), arguments)
    start = rows[0][0] if start is None else start
    end = rows[-1][0] + MINUTE
    cases = []
    for arg in arguments:
        times, values = source.series(arg)
        samples = []
        for close in (times[0], times[len(times) // 2], times[-1]):
            for point, shift in ((close - 1, 0), (close, 0), (close, 1), (close - 1, 1)):
                samples.append(dict(timeMs=point, shift=shift, value=source.at(dict(arg, shift=shift), point)))
        cases.append(dict(argument=arg, values=values, samples=samples))
    filters = signal_filters(source, arguments) if signals else {}
    expected = freeze_signals(schedule(source, filters, start, end))
    if any(not item["events"] for item in expected.values()):
        raise ValueError(f"{name}: signal family without events")
    return dict(name=name, rows=bars_json(rows), warm={str(tf): bars_json(bars) for tf, bars in warm.items()},
                closeTimes=source.series(arguments[0])[0], series=cases, filters=filters, signals=expected,
                startMs=start, endMs=end)


def synthetic():
    start = epoch("2026-03-01T22:00:00+00:00")
    rows = []
    for i in range(242):
        close = 70 + (i // 18 % 3 - 1) * (i % 18) * .63 + ((i * 17) % 31) / 19
        opening = close + (i % 7 - 3) / 8
        high, low = max(close, opening) + .21 * (i % 6), min(close, opening) - .18 * (i % 5)
        volume = ((i * 13) % 27) / 3
        rows.append([start + i * MINUTE, opening, high, low, close, volume, close * volume])
    yield create_case("variable-utc", rows, {}, 1, include_overrides=True, signals=True)
    yield create_case("flat-zero-volume", [[row[0], 76.37, 76.37, 76.37, 76.37, 0, 0] for row in rows[:204]], {}, 1)
    yield create_case("one-candle", rows[:1], {}, 1)
    almost_flat = []
    for index, row in enumerate(rows[:40]):
        price = 100.0 + (index % 7 - 3) * .000000000000028421709430404
        almost_flat.append([row[0], price, price, price, price, row[5], price * row[5]])
    # An almost-flat HLC can magnify a one-ULP difference in CCI and RVI.
    yield create_case("almost-flat", almost_flat, {}, 1)
    for label, scale in (("tiny-prices", 1e-180), ("large-prices", 1e180)):
        extreme = []
        for index, row in enumerate(rows[:40]):
            price = scale * (1 + index % 3)
            extreme.append([row[0], price, price, price, price, row[5], price * row[5]])
        yield create_case(label, extreme, {}, 1, include_overrides=True)


def invalid_inputs():
    from simulator.research_indicators import INDICATORS
    from simulator.signals import ClosedSeries

    source = ClosedSeries([[0, 100, 101, 99, 100, 1, 100]], {})
    args = [dict(name="Unknown Research"), dict(name="MACD", unexpected=1),
            dict(name="Arnaud Legoux Moving Average", offset=-1),
            dict(name="Arnaud Legoux Moving Average", offset=1.1),
            dict(name="Arnaud Legoux Moving Average", sigma=10000),
            dict(name="Least Squares Moving Average", period=1),
            dict(name="Least Squares Moving Average", offset=-1),
            dict(name="Least Squares Moving Average", offset=1.0)]
    for name, (_, defaults) in sorted(INDICATORS.items()):
        for param in defaults:
            args.extend(dict(name=name, **{param: value}) for value in (True, "4"))
            if param not in ("offset", "atr_period"):
                args.append(dict(name=name, **{param: None}))
            if param != "offset":
                args.append(dict(name=name, **{param: 0}))
            if param not in ("offset", "k", "sigma", "inner_amp"):
                args.append(dict(name=name, **{param: 2.5}))
    for arg in args:
        arg.update(tf=1, method="closed")
        try:
            source.series(arg)
        except (ValueError, TypeError):
            continue
        raise ValueError(f"Unexpected valid Python argument: {arg}")
    overflow = [
        dict(name="Turtle Zone (Upper)", period=1, inner_amp=10000, tf=1, method="closed"),
        dict(name="Arnaud Legoux Moving Average", offset=0, sigma=1e200, tf=1, method="closed"),
    ]
    for arg in overflow:
        try:
            ClosedSeries([[0, 100, 105, 95, 100, 1, 100]], {}).series(arg)
        except OverflowError:
            continue
        raise ValueError(f"Unexpected finite Python result: {arg}")
    return [*(dict(argument=arg, overflow=False) for arg in args),
            *(dict(argument=arg, overflow=True) for arg in overflow)]


def generate(data, root, archive):
    root.mkdir(parents=True, exist_ok=True)
    sources, windows = {}, {}
    if archive is None:
        small = root / "small.json"
        small.write_text("[\n" + ",\n".join(json.dumps(case, allow_nan=False) for case in synthetic()) + "\n]\n",
                         encoding="utf-8", newline="\n")
        write_json(root / "invalid.json", invalid_inputs())
        files = ["small.json", "invalid.json"]
    else:
        sources, history = historical(data, archive)
        files = []
        for label, name, interval in zip(CASES, ("continuous", "split"), (5, 15), strict=True):
            rows, warm = decode(history[name])
            warm = {interval: warm[interval]} if name == "split" else {}
            window = create_case(label, rows, warm, interval, signals=True, start=SPLIT if warm else None)
            if any(not any(value is not None for value in item["values"]) for item in window["series"]):
                raise ValueError(f"{label}: one or more indicators are entirely undefined")
            if len(window["closeTimes"]) != (788 if interval == 5 else 262):
                raise ValueError(f"{label}: unexpected length")
            filename = label + ".json"
            (root / filename).write_text(json.dumps(window, allow_nan=False) + "\n", encoding="utf-8", newline="\n")
            files.append(filename)
            windows[label] = dict(market="SOLUSDT", startMs=window["startMs"], endMs=window["endMs"],
                                  intervalMinutes=interval, minuteBars=len(rows), candles=len(window["closeTimes"]),
                                  warmCandles=len(warm.get(interval, [])))
    write_json(root / "manifest.json", dict(pythonCommit=ORACLE_SHA, families=FAMILIES, windows=windows,
               sources=sources, fixtureSha256={name: sha256(root / name) for name in files}))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", required=True, type=Path)
    parser.add_argument("--archive", type=Path)
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as checkout:
        generate(oracle(Path(checkout)), args.out, args.archive)
