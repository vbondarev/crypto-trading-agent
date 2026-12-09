"""Prepare the frozen S01 fixture and run the pinned Python replay."""

import argparse
import csv
from datetime import datetime
import hashlib
import io
import json
import math
from pathlib import Path
import subprocess
import sys
import tarfile
import tempfile


ROOT = Path(__file__).resolve().parents[3]
FIXTURES = Path(__file__).resolve().parents[1] / "Fixtures" / "S01"
ORACLE_SHA = "0025a5d81e891234b09cf956e1665345ade254c2"
MINUTE = 60_000


def extract_oracle(target):
    archive = subprocess.check_output(["git", "archive", ORACLE_SHA, "simulator"], cwd=ROOT)
    with tarfile.open(fileobj=io.BytesIO(archive)) as snapshot:
        snapshot.extractall(target, filter="data")


def use_oracle(target):
    sys.path.insert(0, str(target))
    from simulator.core import simulate

    return simulate


def read_json(path):
    return json.loads(path.read_bytes())


def write_json(path, value):
    path.write_bytes((json.dumps(value, ensure_ascii=False, indent=2, allow_nan=False) + "\n").encode())


def sha256(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def epoch(iso):
    return int(datetime.fromisoformat(iso).timestamp() * 1000)


def prepare(path):
    return prepare_input(read_json(path))


def prepare_input(value, *, series_side=None):
    o = value["options"]
    instrument = value["instrument"]
    trade, mark = value["trade"], value["mark"]
    start, end = value["startMs"], value["endMs"]
    signals = set(value["signals"]) if series_side else {value["signalMs"]}
    side = o["side"] if series_side is None else series_side
    if side not in ("LONG", "SHORT") or (series_side is None and side != "LONG"):
        raise ValueError("Unsupported direction")
    if (o["calculation"], o["exit"], o["nextOpen"]) != ("Full Candle", "fixed", True) or (
        o["firstOrderOffset"], o["stop"], o["reinvest"], o["slippage"]
    ) != (0, None, 0, 0):
        raise ValueError("Unsupported execution settings")
    if (start < 0 or start % MINUTE or end % MINUTE or end <= start
            or any(not start <= signal <= end or signal % MINUTE for signal in signals)):
        raise ValueError("Invalid window or entry signal")
    if len(trade) != (end - start) // MINUTE or len(mark) != len(trade):
        raise ValueError("Trade and Mark must cover the replay window")

    for series in (trade, mark):
        for index, (t, opening, high, low, close) in enumerate(series):
            if (t != start + index * MINUTE or not all(map(math.isfinite, (opening, high, low, close)))
                    or not 0 < low <= min(opening, close) <= max(opening, close) <= high):
                raise ValueError(f"Invalid candle at {t}")
    if not all(math.isfinite(v) and v > 0 for v in
               (instrument["priceTick"], instrument["quantityStep"], o["budget"], o["leverage"],
                o["budget"] * o["leverage"])):
        raise ValueError("Invalid instrument or order size settings")
    if not all(math.isfinite(v) and v >= 0 for v in
               (instrument["minimumQuantity"], instrument["minimumNotional"], o["makerFee"],
                o["takerFee"], o["takeProfit"])):
        raise ValueError("Invalid instrument minimum, fee or take profit")

    cfg = dict(deposit_usdt=o["budget"], leverage=o["leverage"], maker_fee=o["makerFee"],
               taker_fee=o["takerFee"], pnl=o["takeProfit"], offsets=[0], weights=[1],
               mode="SIMPLE" if series_side else "CUSTOM", side=-1 if side == "SHORT" else 1,
               exit="fixed", stop=None, slippage=0, reinvest=0, allow_entry_on_exit_bar=False, next_open=True)
    engine_instrument = {
        "priceFilter": {"tickSize": instrument["priceTick"]},
        "lotSizeFilter": {"qtyStep": instrument["quantityStep"], "minOrderQty": instrument["minimumQuantity"],
                          "minNotionalValue": instrument["minimumNotional"]},
    }
    return (trade, mark, {}, engine_instrument), signals, cfg, start, end


def replay(prepared, simulate):
    data, entries, cfg, start, end = prepared
    minutes = []
    result, trades, _ = simulate(data, entries, {}, cfg, start, end, full_candle=True,
                                 on_minute=lambda *point: minutes.append(point))
    return result, trades, minutes


def project_trade(deal, cfg):
    return dict(entryMs=epoch(deal["entry_utc"]), exitMs=epoch(deal["exit_utc"]),
                side="LONG" if cfg["side"] == 1 else "SHORT",
                reason=deal["exit_reason"], filledOrders=deal["filled"], entryPrice=deal["average_entry"],
                exitPrice=deal["exit_price"], quantity=deal["quantity"], pricePnl=deal["price_pnl"],
                entryFee=deal["notional"] * cfg["taker_fee"],
                exitFee=deal["quantity"] * deal["exit_price"] * cfg["maker_fee"], net=deal["net"])


def project(output, cfg):
    result, trades, minutes = output
    trade = None
    if trades:
        deal, = trades
        trade = project_trade(deal, cfg)
    position = result["open_position"]
    if position is not None:
        position = dict(entryMs=epoch(position["entry_utc"]), entryPrice=position["average_entry"],
                        quantity=position["quantity"], net=position["net"])
    return dict(trade=trade, position=position, fees=result["fees"], totalNet=result["total_net"],
                entryDeferred=bool(result["next_open_deferrals"]), entryRejected=bool(result["rejected"]),
                minutes=[dict(timeMs=t, equity=e, realized=r, quantity=q, markPrice=m)
                         for t, e, r, q, m in minutes])


def read_csv(path):
    with path.open(encoding="utf-8", newline="") as source:
        return list(csv.DictReader(source))


def freeze(config_path, replay_dir, output, simulate):
    from simulator.data import read_source

    config = read_json(config_path)
    evidence = {}

    def source(kind):
        specs = config["data"][kind]
        if isinstance(specs, dict):
            specs = [specs]
        return [row for spec in specs
                for row in read_source(spec, config_path.parent, evidence, market=config["market"])]

    start, end = map(epoch, ("2026-01-06T20:29:00+00:00", "2026-01-06T21:36:00+00:00"))
    midnight = "2026-01-06T00:00:00+00:00"
    curve_path = replay_dir / "configured-equity.csv"
    ledger_path = replay_dir / "configured-trades.csv"
    signals_path = replay_dir / "configured-signals.json"
    snapshot, = (row for row in read_csv(curve_path) if row["utc"] == midnight)
    ledger = read_csv(ledger_path)
    if float(snapshot["open_net"]) != 0 or any(epoch(row["entry_utc"]) < start < epoch(row["exit_utc"]) for row in ledger):
        raise ValueError("Expected a flat position at the budget snapshot and window start")
    cfg = dict(config["engine"], allow_entry_on_exit_bar=config["execution"]["allow_entry_on_exit_bar"])
    cfg["deposit_usdt"] = float(snapshot["budget"])
    for deal in sorted(ledger, key=lambda row: epoch(row["exit_utc"])):
        if epoch(midnight) < epoch(deal["exit_utc"]) <= start:
            cfg["deposit_usdt"] += max(0, float(deal["price_pnl"]) - float(deal["fees"])) * cfg["reinvest"]

    trade, mark = (sorted([int(row[0]), *map(float, row[1:5])] for row in source(kind)
                          if start <= int(row[0]) < end) for kind in ("trade", "mark"))
    funding = {int(row["fundingRateTimestamp"]): float(row["fundingRate"]) for row in source("funding")
               if start <= int(row["fundingRateTimestamp"]) < end}
    instrument, = source("instrument")
    signal, = (s for s in read_json(signals_path) if start <= s <= end)
    if funding or len(trade) != 67 or len(mark) != 67:
        raise ValueError("Unexpected SOL-014 window coverage")

    input_data = dict(startMs=start, endMs=end, signalMs=signal, trade=trade, mark=mark, instrument={
        "priceTick": float(instrument["priceFilter"]["tickSize"]),
        "quantityStep": float(instrument["lotSizeFilter"]["qtyStep"]),
        "minimumQuantity": float(instrument["lotSizeFilter"]["minOrderQty"]),
        "minimumNotional": float(instrument["lotSizeFilter"]["minNotionalValue"]),
    }, options=dict(budget=cfg["deposit_usdt"], leverage=cfg["leverage"], makerFee=cfg["maker_fee"],
                    takerFee=cfg["taker_fee"], takeProfit=cfg["pnl"], calculation="Full Candle",
                    side="LONG", exit="fixed", nextOpen=True, firstOrderOffset=0, stop=None,
                    reinvest=0, slippage=0))

    output.mkdir(parents=True, exist_ok=True)
    fixture = output / "sol-014-input.json"
    expected = output / "sol-014-expected.json"
    write_json(fixture, input_data)
    prepared = prepare(fixture)
    actual = project(replay(prepared, simulate), prepared[2])
    original = project(replay(((trade, mark, funding, instrument), {signal}, cfg, start, end), simulate), cfg)
    expected_times = ("2026-01-06T20:30:00+00:00", "2026-01-06T21:35:00+00:00")
    if (original != actual or not actual["trade"] or actual["position"] is not None or
            (actual["trade"]["entryMs"], actual["trade"]["exitMs"]) != tuple(map(epoch, expected_times))):
        raise ValueError("Simplified SOL-014 does not reproduce the pinned original projection")

    write_json(expected, actual)
    write_json(output / "manifest.json", {
        "scenario": "SOL-014", "pythonCommit": ORACLE_SHA, "market": config["market"],
        "startUtc": "2026-01-06T20:29:00Z", "endUtcExclusive": "2026-01-06T21:36:00Z",
        "source": "Archive 2026-12-07, link-full-candle-next-open-fix/sol/SOL-014-config.json",
        "signalSource": "SOL-014/configured-signals.json, filtered to the window",
        "budget": "Flat 00:00 UTC snapshot plus max(0, price_pnl - fees) * reinvest per prior close",
        "sourceSha256": {**{Path(p).name: digest for p, digest in evidence.items()},
                         **{p.name: sha256(p) for p in (config_path, ledger_path, curve_path, signals_path)}},
        "fixtureSha256": {path.name: sha256(path) for path in (fixture, expected)},
    })


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Freeze the S01 historical fixture using the pinned Python replay.")
    parser.add_argument("--archive-config", type=Path, required=True)
    parser.add_argument("--archive-run", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="s01-python-") as checkout:
        extract_oracle(Path(checkout))
        simulate = use_oracle(Path(checkout))
        freeze(args.archive_config, args.archive_run, args.out, simulate)
