"""Freeze S02.06 partial-exit evidence from the pinned Python simulator."""

import argparse
from copy import deepcopy
from itertools import product
import json
from math import fsum
from random import Random
from pathlib import Path
import tempfile

import grid_oracle
from history_fixture import oracle
from money_replay import ArchiveEvidenceError, SIDES, scenario
from s01_replay import ORACLE_SHA, sha256, use_oracle, write_json
from signal_replay import configure_actions, historical as signal_history, prepare as prepare_actions


def configure(value, takes, protection=None):
    value["options"].update(exit="partial", partialExit=dict(
        takes=[dict(offset=offset, share=share) for offset, share in takes],
        breakEven=dict(basis=protection[0], offset=protection[1]) if protection is not None else None))
    return value


def prepare(value):
    prepared, actions = prepare_actions(value)
    partial = value["options"]["partialExit"]
    prepared[2].update(take_profits=partial["takes"], break_even=partial["breakEven"])
    return prepared, actions


def synthetic():
    two = ((.01, .5), (.08, .5))
    three = ((.01, .25), (.02, .25), (.03, .5))

    def case(bars, *, takes=two, protection=None, marks=None, entries=(1,), rates=None, rule=None,
             next_open=False, **actions):
        value = scenario(bars, marks or [x if isinstance(x, (int, float)) else x[3] for x in bars],
                         entries, budget=actions.pop("budget", 100), leverage=1,
                         makerFee=actions.pop("maker", .001), takerFee=actions.pop("taker", .002),
                         rates=rates, rule=rule, reinvest=actions.pop("reinvest", .5))
        return configure(configure_actions(value, next_open=next_open, **actions), takes, protection)

    yield "open-ledger", case([100, 102, 101, 101], takes=((.02, .5), (.04, .5)), rates={2: .01})
    yield "signal-stop-remainder", case([100, 102, 99], takes=((.02, .5), (.04, .5)),
                                       marks=[100, 102, 101], signal_stop=True, protect=(3,))
    yield "ordinary-stop-remainder", case([100, 102, 90], stop=.05)
    yield "reinvest-next-trade", case([100, 102, 103, 100, 100], entries=(1, 4), rates={2: .01},
                                     takes=((.02, .5), (.03, .5)), reinvest=1)
    yield "long-open-arm", case([100, [105, 106, 99, 104]], protection=("average", .02))
    yield "long-range-arm", case([100, [100, 106, 99, 104]], protection=("average", .02))
    for basis in ("take_profit", "average"):
        yield "second-basis-" + basis, case([100, 102, 104, [103, 103, 100, 102]],
                                           takes=((.01, .3), (.03, .3), (.09, .4)), protection=(basis, 0))
    for names, takes in (("two", ((.01, .5), (.02, .5))), ("three", three)):
        yield "short-resting-" + names, case([100, [99.5, 99.6, 98.8, 99], [99.5, 101, 97, 99]],
                                              side="SHORT", takes=takes, protection=("average", 0))
    yield "short-two-range-legs", case([100, [100, 100, 97, 99]], side="SHORT", takes=three)
    yield "short-two-opening-legs", case([100, [98.9, 99.2, 97, 99]], side="SHORT", takes=three)
    yield "miss-by-one-tick", case([100, [100, 100.99, 99, 100]])
    yield "zero-take-zero-minimum", case([100, 102, 103], budget=10, rule=dict(quantityStep=.1, minimumQuantity=0))
    yield "custom-add-after-take", case([100, 102, [100, 100, 94, 95]], budget=200, mode="CUSTOM",
                                        weights=(1, 1), offsets=(0, .05))
    for armed in (False, True):
        yield f"queued-signal-add-{armed}", case(
            [100, [100, 100, 94, 94], 101.01], next_open=True, add=(2,), offsets=(0, .05), weights=(1, 1),
            protection=("average", 0) if armed else None, budget=200)
    yield "zero-take", case([100, 102, 103], budget=10, rule=dict(quantityStep=.1, minimumQuantity=.1))
    yield "below-minimum-remainder", case([100, 102, 103], budget=30, takes=((.01, .7), (.03, .3)),
                                          rule=dict(quantityStep=.1, minimumQuantity=.2))
    yield "take-below-minimum-notional", case([100, 102], budget=10, takes=((.01, .2), (.03, .8)))
    yield "final-partial-no-reentry", case([100, 102, 100], takes=((.01, 1),), entries=(0, 2), next_open=True)
    yield "forty-levels", case([100, 102], takes=tuple((.01 * i, .025) for i in range(1, 41)))
    rng = Random(0)
    weights = [rng.random() for _ in range(40)]
    takes = tuple((.02 * i, weight / fsum(weights)) for i, weight in enumerate(weights, 1))
    yield "forty-closed-legs", case([232.74] + [233 + 232.74 * .02 * i for i in range(1, 41)], takes=takes,
                                    full=False, budget=50_000_000, maker=.00237, taker=.00589, reinvest=1)
    yield "short-candle-rounding", case([100, [99.4, 99.6, 98.8, 99.1]], side="SHORT", full=False,
                                        takes=((.01005, .5), (.02, .5)), protection=("average", .01005))


BASELINE = {
    "grid-LONG": (24, 18, 0, False, 0), "grid-SHORT": (23, 19, 0, True, 1),
    "be-open-LONG": (32, 24, 16, False, 0), "be-open-SHORT": (33, 28, 13, False, 0),
    "be-close-LONG": (31, 24, 13, True, 1), "be-close-SHORT": (33, 28, 13, True, 0),
}


def historical(data, archive):
    sources, inputs = signal_history(data, archive)
    cases = {}
    for kind, side in product(("grid", "be-open", "be-close"), SIDES):
        source = "close" if kind == "be-close" else "fixed"
        value = deepcopy(inputs[f"{source}-{side}"])
        value["options"]["grid"]["mode"] = "CUSTOM"
        value["options"]["signalTakeThreshold"] = None
        value["actions"].update(adds=[], exits=[])
        cases[f"{kind}-{side}"] = configure(value, ((.006, .4), (.013, .6)),
                                            ("take_profit", 0) if kind != "grid" else None)
    return sources, cases


def generate(target, data, simulate, archive):
    target.mkdir(parents=True, exist_ok=True)
    hashes, sources = {}, {}
    if archive is None:
        path = target / "small.json"
        cases = []
        for name, value in synthetic():
            prepared, actions = prepare(value)
            cases.append(dict(name=name, input=value, expected=grid_oracle.expected(prepared, simulate, actions)))
        path.write_text("[\n" + ",\n".join(json.dumps(case, allow_nan=False) for case in cases) + "\n]\n",
                        encoding="utf-8", newline="\n")
        hashes[path.name] = sha256(path)
    else:
        sources, cases = historical(data, archive)
        for name, value in cases.items():
            prepared, actions = prepare(value)
            reference = grid_oracle.expected(prepared, simulate, actions)
            series = reference["series"]
            observed = (len(series["trades"]), series["partialTakeFills"], series["breakEvenExits"],
                        series["position"] is not None, len((series["position"] or {}).get("exitLegs", [])))
            if observed != BASELINE[name] or len(series["minutes"]) != 3942 or len(value["funding"]) != 9:
                raise ValueError(f"Unexpected historical control for {name}: {observed}")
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
