"""Freeze the tie-break between a candle's take and stop using the pinned Python simulator."""

import argparse
from copy import deepcopy
import csv
from decimal import Decimal, InvalidOperation
import gzip
import json
from pathlib import Path
import tempfile
from unittest.mock import patch

import grid_oracle
from history_fixture import oracle
from money_replay import ArchiveEvidenceError, historical as normalize_history, scenario, START
from partial_replay import configure as configure_partial, prepare as prepare_partial
from s01_replay import MINUTE, ORACLE_SHA, read_json, sha256, use_oracle, write_json
from signal_replay import configure_actions, prepare as prepare_actions


ARCHIVE_NAME = "SOLUSDT2026-12-01.csv.gz"
ARCHIVE_BYTES = 13144141
ARCHIVE_SHA = "413b92137ad77a657a2f2e7872087721e0cee6fef3ce584d668328c46240edb1"
ARCHIVE_URL = "https://public.bybit.com/trading/SOLUSDT/" + ARCHIVE_NAME
CONTROLS = {
    "take-first": (1796138160000, .0006362912252322328, .0015571546324218977, 1104, "TP", 72.99, 72.815434),
    "stop-first": (1796138400000, .00022537004881173495, .0012838656366433998, 581, "STOP", 72.775442, 72.775442),
}


def prepare(value):
    from simulator import data

    prepared, actions = (prepare_partial(value) if value["options"]["exit"] == "partial"
                         else prepare_actions(value))
    rows, _, _, _ = prepared[0]
    start, end = prepared[3:5]
    documents, candles, sources = {}, [], []
    for index, minute in enumerate(value["tradeTickMinutes"]):
        stamp = minute["startMs"]
        if start <= stamp < end and not (stamp - start) % MINUTE:
            candles.append([*rows[(stamp - start) // MINUTE], minute["volume"]])
        name = f"minute-{index}"
        documents[name] = [[tick[key] for key in ("timeSeconds", "symbol", "price", "quantity")]
                           for tick in minute["ticks"]]
        sources.append(dict(path=name, minute_ms=stamp))
    config = dict(market=dict(symbol=value["marketSymbol"]), period=dict(start_ms=start, end_ms=end),
                  data=dict(trade_ticks=sources))
    with patch.object(data, "read_source", new=lambda spec, *args, **kwargs: documents[spec["path"]]):
        ticks = data.load_trade_ticks(config, None, candles, {})
    return prepared, actions, ticks


def pack(stamp, volume, ticks):
    return dict(startMs=stamp, volume=volume, ticks=ticks)


def synthetic():
    stamp = START + 2 * MINUTE
    second = Decimal(stamp) / 1000
    bar = [100, 106, 94, 100]
    take_first = [(0, 100.01), (".0001", 105), (".0002", 95), (1, 106), (2, 94), (59, 100)]
    stop_first = [(0, 100), (".0001", 95), (".0002", 105), (1, 106), (2, 94), (59, 100)]
    equal_take = [(0, 100), (1, 105), (1, 95), (2, 106), (3, 94), (59, 100)]
    equal_stop = [(0, 100), (1, 95), (1, 105), (2, 106), (3, 94), (59, 100)]

    def case(*, prices=bar, path=take_first, entries=(0,), take=.05, stop=.05, **settings):
        candles = [100, 100, prices, 100]
        value = scenario(candles, [100, 101, 102, 103], entries, budget=100, leverage=1, takeProfit=take,
                         makerFee=.001, takerFee=.002, reinvest=.5, rates={2: .01})
        configure_actions(value, stop=stop, **settings)
        value.update(marketSymbol="TESTUSDT", tradeTickMinutes=[])
        if path:
            ticks = [dict(timeSeconds=str(second + Decimal(str(delta))), symbol="TESTUSDT",
                          price=str(price), quantity="1") for delta, price in path]
            value["tradeTickMinutes"] = [pack(stamp, len(ticks), ticks)]
        return value

    for name, path in (("sub-ms-take-first", take_first), ("sub-ms-stop-first", stop_first),
                       ("equal-take-first-in-file", equal_take), ("equal-stop-first-in-file", equal_stop),
                       ("without-ticks", None)):
        yield name, case(path=path, entries=(0, 3))
    yield "entry-on-candle-open", case(entries=(2,))
    yield "limit-on-candle", case(entries=(1,), first=.01)
    yield "add-on-candle", case(mode="CUSTOM", offsets=(0, .02), weights=(1, 1))
    yield "candle-mode", case(full=False, next_open=False, entries=(1,))
    yield "short", case(side="SHORT")
    yield "close-stop", case(close_stop=True, prices=[100, 106, 94, 94],
                              path=[*take_first[:-1], (59, 94)])
    yield "signal-protection-configured", case(signal_stop=True)
    yield "signal-exit", case(signal_take=True)
    yield "partial-exit", configure_partial(case(), ((.05, .5), (.08, .5)))
    yield "gap-below-stop", case(prices=[94, 106, 93, 100],
                                path=[*take_first[:4], (2, 93), (59, 100)])
    yield "open-equals-stop", case(prices=[95, 106, 94, 100])
    yield "open-equals-take", case(prices=[105, 106, 94, 100])
    yield "miss-take-by-one-tick", case(prices=[100, 104.99, 94, 100],
                                      path=[(0, 100), (1, 104.99), (2, 94), (59, 100)])
    yield "miss-stop-by-one-tick", case(prices=[100, 106, 95.01, 100],
                                      path=[(0, 100), (1, 106), (2, 95.01), (59, 100)])
    last = case()
    last["endMs"] -= MINUTE
    last["trade"].pop()
    last["mark"].pop()
    yield "right-boundary", last


def extract_minutes(path):
    if not path.is_file():
        raise ArchiveEvidenceError(f"NEEDS_DATA: {ARCHIVE_NAME}")
    if path.stat().st_size != ARCHIVE_BYTES or sha256(path) != ARCHIVE_SHA:
        raise ArchiveEvidenceError(f"UNVERIFIED: SHA-256 mismatch for {ARCHIVE_NAME}")
    minutes = {case[0]: [] for case in CONTROLS.values()}
    with gzip.open(path, "rt", encoding="utf-8", newline="") as stream:
        for tick in csv.DictReader(stream):
            minute = int(Decimal(tick["timestamp"]) // 60) * MINUTE
            if minute in minutes:
                minutes[minute].append(dict(timeSeconds=tick["timestamp"], symbol=tick["symbol"],
                                            price=tick["price"], quantity=tick["size"]))
    return minutes


def historical(data, archive, tick_archive):
    sources, normalized = normalize_history(data, archive)
    cfg = read_json(archive / "full.json")
    rows, _, _, _, _, _ = data.load_data(cfg, archive)
    volumes = {r[0]: r[5] for r in rows}
    extracted = extract_minutes(tick_archive)
    evidence = dict(url=ARCHIVE_URL, name=ARCHIVE_NAME, bytes=ARCHIVE_BYTES, sha256=ARCHIVE_SHA, minutes={})
    cases = {}
    for name, (stamp, take, stop, count, _, _, _) in CONTROLS.items():
        trades = extracted[stamp]
        if len(trades) != count:
            raise ArchiveEvidenceError(f"UNVERIFIED: expected {count} trades in {stamp}")
        minute = pack(stamp, volumes[stamp], trades)
        evidence["minutes"][str(stamp)] = dict(trades=count, volume=volumes[stamp])
        for with_ticks in (True, False):
            value = deepcopy(normalized["full"])
            value["signals"] = [stamp - MINUTE]
            value["options"]["takeProfit"] = take
            configure_actions(value, mode="CUSTOM", stop=stop)
            value.update(marketSymbol=cfg["market"]["symbol"], tradeTickMinutes=[minute] if with_ticks else [])
            cases[name if with_ticks else f"{name}-candle"] = value
    return sources, evidence, cases


def reference(value, simulate):
    prepared, actions, ticks = prepare(value)
    return grid_oracle.expected(prepared, simulate, actions, trade_ticks=ticks)


def generate(target, data, simulate, archive, tick_archive):
    target.mkdir(parents=True, exist_ok=True)
    hashes, sources, evidence = {}, {}, {}
    if archive is None:
        path = target / "small.json"
        cases = [dict(name=name, input=value, expected=reference(value, simulate)) for name, value in synthetic()]
        path.write_text("[\n" + ",\n".join(json.dumps(case, allow_nan=False) for case in cases) + "\n]\n",
                        encoding="utf-8", newline="\n")
        hashes[path.name] = sha256(path)
    else:
        sources, evidence, inputs = historical(data, archive, tick_archive)
        for label, value in inputs.items():
            expectation = reference(value, simulate)
            name = label.removesuffix("-candle")
            stamp, _, _, _, reason, with_ticks, without_ticks = CONTROLS[name]
            enabled = name == label
            expected_price = with_ticks if enabled else without_ticks
            expected_reason = reason if enabled else "STOP"
            trades = expectation["series"]["trades"]
            events = [row for row in expectation["events"] if row["kind"] == "trade_tick_order"]
            if (len(trades) != 1 or trades[0]["reason"] != expected_reason
                    or abs(trades[0]["exitPrice"] - expected_price) > 1e-9 or trades[0]["exitMs"] != stamp + MINUTE
                    or len(events) != int(enabled)
                    or len(expectation["series"]["minutes"]) != 3942 or len(value["funding"]) != 9):
                raise ArchiveEvidenceError(f"UNVERIFIED: unexpected Python result for {label}")
            for name, payload in ((label, value), (label + "-expected", expectation)):
                path = target / (name + ".json")
                write_json(path, payload)
                hashes[path.name] = sha256(path)
    manifest = dict(pythonCommit=ORACLE_SHA, fixtureSha256=hashes, sources=sources)
    if evidence:
        manifest["tradeArchive"] = evidence
    write_json(target / "manifest.json", manifest)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--archive", type=Path)
    parser.add_argument("--trades", type=Path)
    args = parser.parse_args()
    if args.archive is not None and args.trades is None:
        parser.error("--trades is required with --archive")
    with tempfile.TemporaryDirectory() as checkout:
        try:
            path = Path(checkout)
            generate(args.out, oracle(path), use_oracle(path), args.archive.resolve() if args.archive else None,
                     args.trades)
        except ArchiveEvidenceError as error:
            raise SystemExit(str(error)) from error
        except FileNotFoundError as error:
            if args.archive is None:
                raise
            missing = Path(error.filename).name if error.filename else "archive input"
            raise SystemExit(f"NEEDS_DATA: {missing}") from error
        except (OSError, EOFError, ValueError, TypeError, KeyError, IndexError, InvalidOperation) as error:
            if args.archive is None:
                raise
            raise SystemExit(f"UNVERIFIED: {error}") from error
