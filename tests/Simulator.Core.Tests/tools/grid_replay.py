"""Generate pinned S02.04 synthetic and Bybit replay evidence."""

import argparse
from copy import deepcopy
from itertools import product
import json
from pathlib import Path
import tempfile

from grid_oracle import expected, prepare
from history_fixture import oracle
from money_replay import ArchiveEvidenceError, SIDES, historical as normalize_history, scenario
from s01_replay import MINUTE, ORACLE_SHA, epoch, read_json, sha256, use_oracle, write_json


def configure(value, *, mode="SIMPLE", side="LONG", full=True, next_open=True, first=.05, pull_up=None,
              offsets=(0,), weights=(1,), resting=None, one_fill=False, priority="pull_up",
              rounding=None, reentry=False, price_scale=None):
    value["options"].update(side=side, calculation="Full Candle" if full else "Candle",
                            nextOpen=next_open, firstOrderOffset=first,
                            grid=dict(mode=mode, offsets=list(offsets), weights=list(weights),
                                      maxRestingLimits=resting, oneFill=one_fill, pullUp=pull_up,
                                      limitEntryPriority=priority, limitRounding=rounding,
                                      allowEntryOnExitBar=reentry))
    if price_scale is not None:
        value["instrument"]["priceScale"] = price_scale
    return value


def synthetic():
    for side, full, next_open in product(SIDES, (True, False), (True, False)):
        direction = 1 if side == "LONG" else -1
        ref = 100 - 4 * direction
        prices = [100, [ref, 106, 90, 100], 100]
        base = scenario(prices, [101, 102, 99], [0, 1, 3], takeProfit=.3)
        yield f"reference-{side}-{full}-{next_open}", configure(base, side=side, full=full, next_open=next_open)
        zero = scenario([100, 100], [100, 100], [0])
        yield f"only-start-{side}-{full}-{next_open}", configure(zero, full=full, next_open=next_open, side=side)

    for side, mode, slots, one in product(SIDES, ("SIMPLE", "CUSTOM"), (1, 2), (False, True)):
        extreme = 80 if side == "LONG" else 120
        result = scenario([100, extreme, extreme, extreme], [101, 102, 103, 104], [1],
                          rates={2: .001}, budget=400, leverage=1, takeProfit=.5)
        yield f"slots-{side}-{mode}-{slots}-{one}", configure(result, side=side, mode=mode, next_open=False,
            offsets=(0, .02, .04, .06), weights=(1, 1, 1, 1), resting=slots, one_fill=one)

    for side, full, priority in product(SIDES, (True, False), ("fill", "pull_up")):
        sign = 1 if side == "LONG" else -1
        for label, opening in (("range", 100), ("atLimit", 100 - sign * 6), ("atPullUp", 100 + sign * 4)):
            prices = [100, [opening, 106, 94, 100 + sign * 4], 100]
            value = scenario(prices, [100, 100, 100], [1, 2], takeProfit=.5)
            yield f"priority-{side}-{full}-{priority}-{label}", configure(
                value, side=side, full=full, next_open=False, priority=priority, pull_up=.03)

    for scale, closing in product((None, 3), (11.740, 11.741, 11.742)):
        value = scenario([11.8, [11.8, 11.81, 11.73, closing]], [11.8, 11.8], [1], takeProfit=.5)
        yield f"scale-{scale}-{closing:.3f}", configure(value, mode="CUSTOM", side="SHORT", next_open=False,
                                                       first=.002, pull_up=.005, price_scale=scale)
    for rounding in (None, "floor"):
        value = scenario([1.3087, [1.3087, 1.329, 1.3087, 1.3087]], [1.3087] * 2, [1],
                         budget=30.55155, leverage=1, rule=dict(priceTick=.0001, quantityStep=.1))
        yield f"size-before-rounding-{rounding}", configure(value, side="SHORT", full=False,
                                                            next_open=False, rounding=rounding, first=.015)
    value = scenario([7.130, [7.130, 7.144, 7.13, 7.13], [7.130, 7.201, 7.13, 7.13]], [7.13] * 3, [1],
                     budget=100.417, leverage=1, rule=dict(priceTick=.001, quantityStep=.1))
    yield "size-both-before-rounding", configure(value, mode="CUSTOM", side="SHORT", first=.002,
                                                 offsets=(0, .01), weights=(50.009, 50.408))

    for side, full, reentry in product(SIDES, (True, False), (True, False)):
        sign = 1 if side == "LONG" else -1
        def bar(opening, extreme, closing):
            values = [100 + sign * move for move in (opening, extreme, closing)]
            return [values[0], max(values), min(values), values[-1]]
        value = scenario([100, bar(1, -2, 0), 100 + sign * 2, 100],
                         [99, 102, 101, 103], [1, 2, 3, 4], rates={2: .01},
                         budget=200, leverage=1, takeProfit=.01)
        yield f"take-conflict-{side}-{full}-{reentry}", configure(
            value, side=side, full=full, first=0, next_open=False,
            offsets=(0, .02), weights=(1, 1), reentry=reentry)
        value = scenario([100, bar(-5, 2, 0), 100], [100, 100, 101], [1, 2],
                         rates={2: .01}, takeProfit=.02)
        yield f"first-and-take-{side}-{full}-{reentry}", configure(
            value, side=side, full=full, next_open=False, reentry=reentry)

    value = scenario([100, [100, 100, 99, 100], [100, 100, 98, 100]], [100] * 3, [1],
                     budget=200, leverage=1, makerFee=.001, takeProfit=.5,
                     rule=dict(quantityStep=1, minimumQuantity=0, minimumNotional=0))
    yield "zero-sized-add", configure(value, first=.01, next_open=False,
                                       offsets=(0, .01), weights=(1, .001))
    yield "reject-one-order", configure(scenario([100, 95], [100, 96], [1], rule=dict(minimumNotional=10)),
                                        offsets=(0, .02), weights=(99, 1), next_open=False)
    for low, label in ((95, "exact"), (95.01, "one-tick-away")):
        value = scenario([100, [100, 100, low, 100]], [100, 101], [1, 2], takeProfit=.5)
        yield label, configure(value, next_open=False)
    for use_next_open in (True, False):
        yield f"last-signal-{use_next_open}", configure(scenario([100], [101], [1]), next_open=use_next_open)
    value = scenario([100, [100, 106, 99, 104], [104, 104, 100, 101], 98], [100] * 4, [1, 3], takeProfit=.5)
    yield "resubmit-after-cancellation", configure(value, next_open=False, pull_up=.03)


def historical(data, archive):
    sources, normalized = normalize_history(data, archive)
    cfg = read_json(archive / "full.json")
    item = data.read_source(cfg["data"]["instrument"], archive, {}, market=cfg["market"])[0]
    full = normalized["full"]
    full["signals"] = [*range(full["startMs"] + MINUTE, full["endMs"], 60 * MINUTE), full["endMs"]]
    full["options"]["takeProfit"] = .008

    def variant(value, **settings):
        return configure(deepcopy(value), resting=2, offsets=(0, .003, .006, .012), weights=(1, 1, 2, 2),
                         price_scale=int(item["priceScale"]) if "priceScale" in item else None, **settings)

    cases = {}
    for side in SIDES:
        cases[f"full-custom-{side}"] = variant(full, side=side, mode="CUSTOM", first=.002, pull_up=.004)
        cases[f"full-simple-{side}"] = variant(full, side=side, first=.002, pull_up=.004)
        cases[f"candle-simple-{side}"] = variant(full, side=side, full=False, next_open=False,
                                                 first=.002, pull_up=.004, one_fill=True)
    lo, hi = [epoch(f"2026-12-01T22:{minute}:00+00:00") for minute in (43, 46)]
    cut = deepcopy(full)
    cut.update(startMs=lo, endMs=hi, signals=[lo + MINUTE],
               trade=[bar for bar in full["trade"] if lo <= bar[0] < hi],
               mark=[bar for bar in full["mark"] if lo <= bar[0] < hi])
    for side, priority in product(SIDES, ("fill", "pull_up")):
        cases[f"ambiguity-{side}-{priority}"] = variant(cut, side=side, full=False, next_open=False,
                                                       first=.001, pull_up=.001, one_fill=True, priority=priority)
    return sources, cases


BASELINE = {
    "full-custom-LONG": (2, 0), "full-custom-SHORT": (16, 3),
    "full-simple-LONG": (5, 0), "full-simple-SHORT": (13, 4),
    "candle-simple-LONG": (5, 0), "candle-simple-SHORT": (13, 5),
}


def generate(target, data, simulate, archive):
    target.mkdir(parents=True, exist_ok=True)
    hashes, sources = {}, {}
    if archive is None:
        path = target / "small.json"
        cases = [dict(name=name, input=value, expected=expected(prepare(value), simulate)) for name, value in synthetic()]
        path.write_text("[\n" + ",\n".join(json.dumps(case, allow_nan=False) for case in cases) + "\n]\n",
                        encoding="utf-8", newline="\n")
        hashes[path.name] = sha256(path)
    else:
        sources, cases = historical(data, archive)
        for name, value in cases.items():
            reference = expected(prepare(value), simulate)
            result = reference["series"]
            if name in BASELINE:
                if ((len(result["trades"]), result["pullUpCancellations"]) != BASELINE[name]
                        or result["position"]["filledOrders"] != 4 or len(result["minutes"]) != 3942
                        or len(result["signals"]) != 67 or len(value["funding"]) != 9):
                    raise ValueError(f"Unexpected historical control: {name}")
            elif (result["ambiguousLimitEntries"] != 1 or bool(result["position"]) != name.endswith("-fill")
                  or result["pullUpCancellations"] != int(name.endswith("-pull_up"))):
                raise ValueError(f"Unexpected boundary control: {name}")
            for label, payload in ((name, value), (name + "-expected", reference)):
                path = target / (label + ".json")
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
            path = Path(checkout)
            generate(args.out, oracle(path), use_oracle(path), args.archive.resolve() if args.archive else None)
        except ArchiveEvidenceError as error:
            raise SystemExit(str(error)) from error
