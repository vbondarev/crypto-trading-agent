"""Freeze Issue #33 scenarios from the unmodified Python oracle."""

import argparse
import json
import math
from pathlib import Path
import tempfile

from s01_replay import (MINUTE, ORACLE_SHA, epoch, extract_oracle, prepare_input, project,
                        project_trade, replay, sha256, use_oracle, write_json)


START = epoch("2026-01-01T00:00:00+00:00")


def scenario(bars, signals, *, minimum=0.01, notional=1, marks=None):
    def candles(values):
        return [[START + i * MINUTE, *bar] for i, bar in enumerate(values)]

    return dict(startMs=START, endMs=START + len(bars) * MINUTE,
                trade=candles(bars), mark=candles(marks or bars),
                signals=[START + i * MINUTE for i in signals],
                instrument=dict(priceTick=0.01, quantityStep=0.01, minimumQuantity=minimum,
                                minimumNotional=notional),
                options=dict(budget=100, leverage=1, makerFee=0.0005, takerFee=0.001, takeProfit=0.02,
                             calculation="Full Candle", exit="fixed", nextOpen=True,
                             firstOrderOffset=0, stop=None, reinvest=0, slippage=0))


def project_series(output, prepared, simulate=None):
    result, trades, minutes = output
    data, signals, cfg, start, end = prepared
    side = "LONG" if cfg["side"] == 1 else "SHORT"
    common = project((result, [], minutes), cfg)
    opened = {epoch(deal["entry_utc"]) for deal in trades}
    if common["position"]:
        opened.add(common["position"]["entryMs"])
    rejected = {epoch(row["t"]) for row in result["rejected"]}
    deferred = {epoch(row["t"]) for row in result["next_open_deferrals"]}
    outcomes = []
    for stamp in sorted(signals):
        if simulate is not None and stamp != start:
            # Only fixture generation requests diagnostic replays.
            trace, _, _ = simulate(data, signals, {}, cfg, start, end, full_candle=True, diagnose_at=stamp)
            reason = trace["diagnostic"]["entry_outcome"]
        elif stamp in opened:
            reason = "opened"
        elif stamp in rejected:
            reason = "grid_rejected"
        elif stamp in deferred:
            reason = "next_open_outside_window"
        elif stamp == end and result["same_bar_reentries_blocked"]:
            reason = "same_bar_reentry_blocked"
        else:
            reason = "position_open"
        outcomes.append(dict(timeMs=stamp, reason=reason))

    journal = [project_trade(deal, cfg) for deal in trades]
    for deal, row in zip(trades, journal):
        if not math.isclose(deal["fees"], row["entryFee"] + row["exitFee"], abs_tol=1e-9, rel_tol=0):
            raise ValueError("Fee allocation differs from Python")
    reasons = [event["reason"] for event in outcomes]
    if (reasons.count("position_open") + reasons.count("same_bar_reentry_blocked") != result["missed"]
            or reasons.count("same_bar_reentry_blocked") != result["same_bar_reentries_blocked"]
            or reasons.count("next_open_outside_window") != len(result["next_open_deferrals"])
            or reasons.count("grid_rejected") != len(result["rejected"])):
        raise ValueError("Signal outcomes differ from Python counters")
    return dict(side=side, trades=journal, signals=outcomes, position=common["position"],
                missed=result["missed"], sameBarReentriesBlocked=result["same_bar_reentries_blocked"],
                fees=result["fees"], realized=result["realized_net"], totalNet=result["total_net"],
                minutes=common["minutes"])


def freeze(directory, simulate):
    directory.mkdir(parents=True, exist_ok=True)
    flat = [100, 101, 99, 100]
    hit = [100, 102, 98, 100]
    series = scenario([flat, hit, flat, hit, flat, flat], [0, 1, 2, 4])
    cases = {
        "lastTake": scenario([hit], [0, 1]),
        "deferred": scenario([hit], [1]),
        "quantity": scenario([flat], [0], minimum=1.01),
        "notional": scenario([flat, flat], [1], notional=101),
        "oneTick": scenario([[100, 101.99, 98.01, 100], hit], [0]),
        "mark": scenario([flat, flat], [1], marks=[flat, [103, 104, 99, 101]]),
        "gapUp": scenario([flat, [103, 104, 103, 103]], [0]),
        "gapDown": scenario([flat, [97, 97, 96, 97]], [0]),
        "empty": scenario([flat], []),
    }
    files = {"input.json": series}
    edges = {}
    for side in ("LONG", "SHORT"):
        def expected(value):
            prepared = prepare_input(value, series_side=side)
            return project_series(replay(prepared, simulate), prepared, simulate)

        files[f"{side}-expected.json"] = expected(series)
        edges[side] = {name: expected(value) for name, value in cases.items()}

    for name, value in files.items():
        write_json(directory / name, value)
    # One self-contained JSON row per edge case keeps diffs local.
    with (directory / "edges.json").open("w", encoding="utf-8", newline="\n") as handle:
        rows = [dict(name=name, input=value, **{side: results[name] for side, results in edges.items()})
                for name, value in cases.items()]
        handle.write("[\n" + ",\n".join(json.dumps(row, allow_nan=False) for row in rows) + "\n]\n")
    hashes = {name: sha256(directory / name) for name in [*files, "edges.json"]}
    write_json(directory / "manifest.json", dict(pythonCommit=ORACLE_SHA, fixtureSha256=hashes))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as checkout:
        extract_oracle(Path(checkout))
        freeze(args.out, use_oracle(Path(checkout)))
