"""Freeze S02.03 using the unmodified Python simulator and normalized inputs."""

import argparse
from copy import deepcopy
from itertools import product
import json
import math
from pathlib import Path
import tempfile

from history_fixture import oracle, slice_window
from s01_replay import MINUTE, ORACLE_SHA, epoch, read_json, sha256, use_oracle, write_json
from s02_replay import project_series


START = epoch("2026-01-01T23:58:00+00:00")
SIDES = ("LONG", "SHORT")


class ArchiveEvidenceError(ValueError):
    """The required evidence is absent or fails verification."""


def verify_archive(root, name, required_files):
    manifest_path = root / name
    try:
        manifest = read_json(manifest_path)
    except FileNotFoundError as error:
        raise ArchiveEvidenceError(f"NEEDS_DATA: {name}") from error
    except (ValueError, OSError) as error:
        raise ArchiveEvidenceError(f"UNVERIFIED: cannot read {name}") from error
    if not isinstance(manifest, dict) or manifest.get("pythonCommit") != ORACLE_SHA:
        raise ArchiveEvidenceError(f"UNVERIFIED: unexpected oracle in {name}")
    hashes = manifest.get("fixtureSha256")
    if not isinstance(hashes, dict) or not set(required_files) <= hashes.keys():
        raise ArchiveEvidenceError(f"UNVERIFIED: missing hashes in {name}")
    for path, digest in hashes.items():
        try:
            actual = sha256(root / path)
        except FileNotFoundError as error:
            raise ArchiveEvidenceError(f"NEEDS_DATA: {path}") from error
        except OSError as error:
            raise ArchiveEvidenceError(f"UNVERIFIED: cannot read {path}") from error
        if actual != digest:
            raise ArchiveEvidenceError(f"UNVERIFIED: SHA-256 mismatch for {path}")
    return manifest


def prepare(scenario, side=None):
    options = scenario["options"]
    start, end = scenario["startMs"], scenario["endMs"]
    side = side or options["side"]
    signals = set(scenario["signals"])
    if start < 0 or end <= start or start % MINUTE or end % MINUTE:
        raise ValueError("Invalid execution window")
    if any(not start <= stamp <= end or stamp % MINUTE for stamp in signals):
        raise ValueError("Invalid signal time")

    def copy_bars(bars):
        if len(bars) != (end - start) // MINUTE:
            raise ValueError("Incomplete candles")
        result = []
        for i, bar in enumerate(bars):
            stamp, opening, high, low, close = bar
            if (stamp != start + i * MINUTE or not all(map(math.isfinite, bar[1:]))
                    or not 0 < low <= min(opening, close) <= max(opening, close) <= high):
                raise ValueError(f"Invalid candle at {stamp}")
            result.append(bar[:])
        return result

    rates = {}
    for key, rate in scenario["funding"].items():
        stamp = int(key)
        if not math.isfinite(rate):
            raise ValueError(f"Invalid funding at {stamp}")
        if start <= stamp < end and stamp % MINUTE == 0:
            rates[stamp] = rate

    rule = scenario["instrument"]
    if side not in SIDES or not 0 <= options["reinvest"] <= 1:
        raise ValueError("Invalid side or reinvestment")
    if not all(math.isfinite(v) and v > 0 for v in (
            rule["priceTick"], rule["quantityStep"], options["budget"], options["leverage"],
            options["budget"] * options["leverage"])):
        raise ValueError("Invalid instrument or sizing")
    if not all(math.isfinite(v) and v >= 0 for v in (
            rule["minimumQuantity"], rule["minimumNotional"], options["makerFee"],
            options["takerFee"], options["takeProfit"])) or not math.isfinite(options["slippage"]):
        raise ValueError("Invalid limits or execution settings")

    instrument = dict(priceFilter=dict(tickSize=rule["priceTick"]), lotSizeFilter=dict(
        qtyStep=rule["quantityStep"], minOrderQty=rule["minimumQuantity"],
        minNotionalValue=rule["minimumNotional"]))
    cfg = dict(deposit_usdt=options["budget"], leverage=options["leverage"], maker_fee=options["makerFee"],
               taker_fee=options["takerFee"], pnl=options["takeProfit"], offsets=[0], weights=[1],
               mode="SIMPLE", side=1 if side == "LONG" else -1, exit="fixed", stop=None,
               slippage=options["slippage"], reinvest=options["reinvest"],
               allow_entry_on_exit_bar=False, next_open=True)
    return (copy_bars(scenario["trade"]), copy_bars(scenario["mark"]), rates, instrument), signals, cfg, start, end


def replay(prepared, simulate):
    data, signals, cfg, start, end = prepared
    minutes = []
    result, trades, _ = simulate(data, signals, {}, cfg, start, end, full_candle=True,
                                 on_minute=lambda *point: minutes.append(point))
    return result, trades, minutes


def expected(prepared, simulate, output=None):
    if output is None:
        output = replay(prepared, simulate)
    result, trades, _ = output
    data, signals, cfg, start, end = prepared
    projection = project_series(output, prepared)
    open_position = projection["position"]
    trade_funding = [t["funding"] for t in trades]
    for deal, funding in zip(projection["trades"], trade_funding, strict=True):
        deal["funding"] = funding
    if open_position is not None:
        remaining_fee = result["fees"] - sum(deal["fees"] for deal in trades)
        entry_fee = open_position["entryPrice"] * open_position["quantity"] * cfg["taker_fee"]
        if not math.isclose(entry_fee, remaining_fee, rel_tol=0, abs_tol=1e-9):
            raise ValueError("Open position commission differs from the fee ledger")
        open_position.update(funding=result["funding"] - sum(trade_funding), entryFee=entry_fee)
    projection.update(funding=result["funding"], finalBudget=result["budget_final"])

    checkpoints = {stamp + MINUTE for stamp in data[2]}
    checkpoints.update(epoch(t["exit_utc"]) for t in trades)
    accrued, budget = 0., cfg["deposit_usdt"]
    for point in projection["minutes"]:
        cut = point["timeMs"]
        if cut in checkpoints:
            # The final signal outcome may change when a prefix ends at that signal.
            # Only read accrued funding and the budget after completed exits.
            prefix, _, _ = simulate(data, {stamp for stamp in signals if stamp <= cut}, {}, cfg,
                                     start, cut, full_candle=True)
            accrued, budget = prefix["funding"], prefix["budget_final"]
        point.update(funding=accrued, budget=budget)
    return projection


def options(**changes):
    return dict(dict(budget=50, leverage=2, makerFee=.005, takerFee=.01, takeProfit=.1,
                     side="LONG", slippage=0, reinvest=.2), **changes)


def scenario(prices, marks, entries, *, rates=None, rule=None, **changes):
    def bars(values):
        return [[START + i * MINUTE, *([x] * 4 if isinstance(x, (int, float)) else x)]
                for i, x in enumerate(values)]
    return dict(startMs=START, endMs=START + len(prices) * MINUTE, trade=bars(prices), mark=bars(marks),
                funding={str(START + i * MINUTE): rate for i, rate in (rates or {}).items()},
                signals=[START + i * MINUTE for i in entries], options=options(**changes),
                instrument=dict(dict(priceTick=.01, quantityStep=.01, minimumQuantity=.01,
                                     minimumNotional=5), **(rule or {})))


def small():
    prices, marks = [100, 100, 110, 100, 100], [100, 100, 105, 100, 97]
    yield "ledger", scenario(prices, marks, [1, 4], rates={1: .5, 2: .01, 5: 1})
    yield "fundingTurnsProfitIntoLoss", scenario(prices, marks, [1, 4], rates={2: .1})
    yield "fundingMasksCostLoss", scenario([100, 100, 101, 100, 100], marks, [1, 4],
                                           rates={2: -.01}, takeProfit=.01)
    yield "noReinvest", scenario(prices, marks, [1, 4], rates={2: .01}, reinvest=0)
    yield "fullReinvest", scenario(prices, marks, [1, 4], rates={2: .01}, reinvest=1)
    yield "reentry", scenario([100, 110, 100], [[101, 102, 100, 100], [105, 106, 99, 99], [98, 103, 95, 97]],
                              [0, 2], rates={1: .01, 2: .1, 3: 1})
    for side, rate in product(SIDES, (-.01, 0, .01, None)):
        label = "missing" if rate is None else str(rate)
        rates = {} if rate is None else {2: rate}
        yield f"funding-{side}-{label}", scenario([100] * 3, [99, 101, [105, 111, 96, 97]], [1],
                                                 rates=rates, side=side)
    for side in SIDES:
        long = side == "LONG"
        target = 102.35 if long else 97.66
        near = target - .01 if long else target + .01
        yield f"slippage-{side}", scenario([100, [100, max(100, near), min(100, near), 100],
                                             [100, max(100, target), min(100, target), 100]],
                                            [99, 102, 98], [0], side=side, slippage=.00345, takeProfit=.02)
        for name, rule in (("minimumEqual", dict(minimumQuantity=1., minimumNotional=100.)),
                           ("belowQuantity", dict(minimumQuantity=1.01, minimumNotional=100.)),
                           ("belowNotional", dict(minimumQuantity=1., minimumNotional=100.01))):
            yield f"{name}-{side}", scenario([100, 100], [99, 99], [1], side=side, rule=rule)


def historical(data, root):
    verify_archive(root, "hashes.json", ["full.json"])
    config = read_json(root / "full.json")
    full = data.load_data(config, root)
    _, _, rates, item, _, evidence = full
    sources = {Path(path).relative_to(root).as_posix(): dict(sha256=digest, bytes=Path(path).stat().st_size)
               for path, digest in evidence.items()}
    if len(sources) != 14 or sum(f["bytes"] for f in sources.values()) != 486510:
        raise ArchiveEvidenceError("UNVERIFIED: unexpected source inventory")
    start, end = (config["period"][key] for key in ("start_ms", "end_ms"))
    funding = {str(t): rate for t, rate in sorted(rates.items())}

    def make(start, end, signals, tp):
        period = dict(period=dict(start_ms=start, end_ms=end))
        trade, mark, _ = slice_window(data, period, full)
        lot = item["lotSizeFilter"]
        instrument = dict(priceTick=float(item["priceFilter"]["tickSize"]), quantityStep=float(lot["qtyStep"]),
                          minimumQuantity=float(lot["minOrderQty"]), minimumNotional=float(lot["minNotionalValue"]))
        return dict(startMs=start, endMs=end, signals=sorted(signals), trade=trade, mark=mark,
                    funding=funding, instrument=instrument, options=options(budget=1000, leverage=1,
                    makerFee=.0005, takerFee=.001, slippage=.0002, reinvest=.5, takeProfit=tp))

    before, boundary, after = (epoch(s + "+00:00") for s in (
        "2026-12-01T23:59:00", "2026-12-02T00:00:00", "2026-12-02T00:02:00"))
    archive_b = epoch("2026-12-02T21:00:00+00:00")
    return sources, dict(full=make(start, end, {start, end, archive_b, *rates}, .02),
                         before=make(before, after, [before], .05),
                         boundary=make(before, after, [boundary], .05))


def generate(output, data, simulate, archive=None):
    output.mkdir(parents=True, exist_ok=True)
    files = {}
    sources = {}
    if archive is None:
        path = output / "small.json"
        cases = [dict(name=name, input=value, expected=expected(prepare(value), simulate))
                 for name, value in small()]
        path.write_text("[\n" + ",\n".join(json.dumps(case, allow_nan=False) for case in cases) + "\n]\n",
                        encoding="utf-8", newline="\n")
        files[path.name] = sha256(path)
    else:
        sources, scenarios = historical(data, archive)
        for name, value in scenarios.items():
            for label, payload in [(name, value), *((f"{name}-{side}", expected(prepare(value, side), simulate))
                                                       for side in SIDES)]:
                path = output / (label + ".json")
                write_json(path, payload)
                files[path.name] = sha256(path)
    write_json(output / "manifest.json", dict(pythonCommit=ORACLE_SHA, fixtureSha256=files, sources=sources))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--archive", type=Path)
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as checkout:
        directory = Path(checkout)
        try:
            generate(args.out, oracle(directory), use_oracle(directory),
                     args.archive.resolve() if args.archive else None)
        except ArchiveEvidenceError as error:
            raise SystemExit(str(error)) from error
