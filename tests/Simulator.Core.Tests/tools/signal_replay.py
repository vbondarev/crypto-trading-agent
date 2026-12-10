"""Freeze S02.05 with the pinned Python simulator and prepared action streams."""

import argparse
from copy import deepcopy
from itertools import product
import json
from pathlib import Path
import tempfile

import grid_oracle
from grid_replay import configure
from history_fixture import oracle
from money_replay import ArchiveEvidenceError, SIDES, historical as normalize_history, scenario, START
from s01_replay import MINUTE, ORACLE_SHA, read_json, sha256, use_oracle, write_json


def configure_actions(value, *, mode="SIGNAL", side="LONG", full=True, next_open=True, first=0, stop=None,
                      basis="anchor_additive", close_stop=False, signal_stop=False, stop_gate=None,
                      signal_take=False, gate=None, add=(), take=(), protect=(), **grid):
    configure(value, mode=mode, side=side, full=full, next_open=next_open, first=first, **grid)
    value["options"].update(exit="signal" if signal_take else "fixed", stop=stop, stopBasis=basis,
                            stopClose=close_stop, signalTakeThreshold=gate,
                            signalStop=dict(offset=stop_gate) if signal_stop else None)
    value["actions"] = dict(adds=[START + i * MINUTE for i in add], exits=[START + i * MINUTE for i in take],
                            stops=[START + i * MINUTE for i in protect])
    return value


def prepare(value):
    data, entry, cfg, start, end, full = grid_oracle.prepare(value)
    options = value["options"]
    cfg.update(exit=options.get("exit", "fixed"), stop=options.get("stop"), stop_close=options.get("stopClose", False),
               stop_basis=options.get("stopBasis", "anchor_additive"))
    if cfg["exit"] == "signal":
        cfg["pnl"] = options.get("signalTakeThreshold")
    if options.get("signalStop") is not None:
        cfg["signal_stop"] = options["signalStop"].copy()
    actions = {key: set(value["actions"][key]) for key in ("adds", "exits", "stops")}
    if any(t < start or t > end or t % MINUTE for values in actions.values() for t in values):
        raise ValueError("Invalid signal time")
    if actions["stops"] and cfg.get("signal_stop") is None:
        raise ValueError("Missing signal protection settings")
    return (data, entry, cfg, start, end, full), actions


def synthetic():
    market_grid = dict(offsets=(0, .02), weights=(1, 1))
    val = scenario([100, 83, 78], [100, 85, 79], [1], budget=11, leverage=1, takerFee=.001, takeProfit=.5)
    yield "retry-add", configure_actions(val, next_open=False, add=(2, 3), offsets=(0, .1), weights=(1, 1))
    val = scenario([100, 100, 97, 200], [100, 100, 100, 200], [1], budget=100,
                   leverage=1, makerFee=0, takerFee=0, takeProfit=2, rule=dict(minimumQuantity=.3))
    yield "rejected-next-open-mark", configure_actions(val, add=(3,), **market_grid)
    for side in SIDES:
        sign = 1 if side == "LONG" else -1
        def bar(opening, extreme, close):
            o, x, c = [100 + sign * i for i in (opening, extreme, close)]
            return [o, max(o, x, c), min(o, x, c), c]
        val = scenario([100, bar(-5, -12, -5), bar(-4, -11, -9), 100], [100, 101, 102, 99], [1],
                       budget=200, leverage=1, slippage=.0002, takeProfit=.5)
        yield f"no-retroactive-stop-{side}", configure_actions(val, side=side, next_open=False, add=(2,),
                                                               stop=.05, **market_grid)
        val = scenario([100, bar(0, -6, -5), 100 - 6 * sign, 100], [100, 101, 104, 98], [1],
                       budget=200, leverage=1, slippage=.0002, rates={2: .01}, takeProfit=.5)
        yield f"funding-before-add-{side}", configure_actions(val, side=side, next_open=True, add=(2,), **market_grid)
        val = scenario([100, bar(0, -6, -5), 100 + 2 * sign], [100, 101, 105], [1],
                       budget=200, leverage=1, rates={2: .01}, takeProfit=.01)
        yield f"open-take-first-{side}", configure_actions(val, side=side, add=(2,), **market_grid)
        val = scenario([100, bar(0, -6, -5), 100], [99, 101, 98], [1],
                       budget=200, leverage=1, takeProfit=.5)
        yield f"limit-add-waits-{side}", configure_actions(val, side=side, next_open=False, first=.05,
                                                           add=(2, 3), **market_grid)
        for basis, close_stop in product(("anchor_additive", "last_fill_percent"), (False, True)):
            val = scenario([100, bar(-1, -8, -8)], [100, 103], [1], budget=200, leverage=1,
                           slippage=.0002, takeProfit=.5)
            yield f"stop-same-limit-bar-{side}-{basis}-{close_stop}", configure_actions(
                val, side=side, mode="CUSTOM", next_open=False, stop=.04, basis=basis,
                close_stop=close_stop, **market_grid)
        val = scenario([100, bar(0, -4.99, 0), bar(0, -5, 0)], [100, 101, 100], [1], takeProfit=.5)
        yield f"ordinary-exact-touch-{side}", configure_actions(val, side=side, next_open=False, stop=.05)
        for gap in (False, True):
            val = scenario([100, bar(-6 if gap else -1, -8, -7)], [100, 101], [1],
                           slippage=.0002, takeProfit=.5)
            yield f"ordinary-gap-{side}-{gap}", configure_actions(val, side=side, next_open=False, stop=.05)
        for offset in (None, -.02, .02):
            move = -2 if offset is None or offset < 0 else 2
            val = scenario([100, 100 + sign * (move / 2), 100 + sign * move], [100, 100, 102], [1],
                           slippage=.0002 if offset is None else 0, takeProfit=.5)
            yield f"signal-stop-{side}-{offset}", configure_actions(val, side=side, next_open=False,
                                              signal_stop=True, stop_gate=offset, protect=(2, 3))
        val = scenario([100, 100 - 2*sign, 100 - 3*sign, 100 - 4*sign], [100, 101, 102, 99], [1],
                       budget=300, leverage=1, takeProfit=.5)
        yield f"signal-stop-uses-new-average-{side}", configure_actions(val, mode="CUSTOM", side=side, next_open=False,
            offsets=(0, .02, .08), weights=(1, 1, 1), stop=.02, signal_stop=True, stop_gate=-.02, protect=(2, 4))
        for gate in (None, 0, .02):
            val = scenario([100, 100 - 2 * sign, 100 + 2 * sign], [100, 101, 100], [1], slippage=0 if gate == .02 else .0002)
            yield f"take-gate-{side}-{gate}", configure_actions(val, side=side, next_open=False,
                                                               signal_take=True, gate=gate, take=(2, 3))
        val = scenario([100, 100 - sign, 100 - 10 * sign], [100, 105, 99], [1], slippage=.0002)
        yield f"stop-after-blocked-take-{side}", configure_actions(val, side=side, next_open=False,
                                             signal_take=True, gate=.02, take=(2,), stop=.05)
        val = scenario([100, 100, 98], [100, 101, 109], [0], rates={2: .01}, takeProfit=.5)
        yield f"exit-next-open-{side}", configure_actions(val, side=side, signal_stop=True, protect=(2,), next_open=True)
        for full in (True, False):
            val = scenario([100, 100, 100], [100] * 3, [1, 2], takeProfit=.5)
            yield f"cancel-pending-{side}-{full}", configure_actions(val, side=side, next_open=False, first=.05,
                                                      full=full, signal_take=True, gate=.1, take=(2,))

    for by_pull, allow in product((False, True), (False, True)):
        candle = [100, 105, 99, 104] if by_pull else [100, 101, 99, 100]
        value = scenario([100, candle, candle[3]], [100, 100, candle[3]], [1, 2])
        yield f"cancel-and-reenter-{by_pull}-{allow}", configure_actions(value, full=False, next_open=False,
            first=.05, pull_up=.03, signal_take=True, gate=.1, take=(2,), reentry=allow)

    for variant in ("entry", "add", "take", "stop", "fixed-beats-stop", "stop-beats-signal"):
        high = 110 if variant == "fixed-beats-stop" else 100
        val = scenario([100, [100, high, 94, 95]], [99, 98], [2] if variant == "entry" else [0],
                       budget=200, leverage=1, takeProfit=.05)
        yield f"end-{variant}", configure_actions(val, add=(2,) if variant == "add" else (),
            take=(2,) if variant in ("take", "stop-beats-signal") else (),
            protect=(2,) if variant in ("stop", "fixed-beats-stop", "stop-beats-signal") else (),
            signal_take=variant in ("take", "stop-beats-signal"),
            signal_stop=variant in ("stop", "fixed-beats-stop", "stop-beats-signal"), **market_grid)
    for side, first, close_stop in product(SIDES, (0, .01), (True, False)):
        sign = 1 if side == "LONG" else -1
        boundary = 100 - sign * 8
        data = [100, [100, 101, 99, 100], [100, max(100, boundary), min(100, boundary), boundary], 100]
        val = scenario(data, [100] * 4, [1, 3], takeProfit=.5)
        yield f"reentry-stop-{side}-{first}-{close_stop}", configure_actions(val, mode="CUSTOM", side=side,
                                                 next_open=True, first=first, stop=.05, close_stop=close_stop)


BASELINE = {
    "fixed-LONG": (35, 0, 10, 0, 0), "fixed-SHORT": (40, 0, 6, 0, 0),
    "next-LONG": (27, 16, 11, 0, 168), "next-SHORT": (29, 23, 5, 1, 164),
    "close-LONG": (27, 16, 11, 0, 168), "close-SHORT": (29, 23, 5, 1, 164),
}


def historical(data, archive):
    sources, normalized = normalize_history(data, archive)
    cfg = read_json(archive / "full.json")
    item = data.read_source(cfg["data"]["instrument"], archive, {}, market=cfg["market"])[0]
    full = normalized["full"]
    start, end = full["startMs"], full["endMs"]

    def schedule(first, period):
        return [*range(start + first * MINUTE, end, period * MINUTE), end]

    full["signals"] = schedule(1, 60)
    full["options"]["takeProfit"] = .006
    result = {}
    for kind, side in product(("fixed", "next", "close"), SIDES):
        value = configure_actions(deepcopy(full), side=side, full=kind != "close", next_open=kind != "close",
            offsets=(0, .003, .006), weights=(1, 1, 2), resting=2, signal_take=kind != "fixed",
            gate=.006 if kind != "fixed" else None, stop=.01, signal_stop=True, stop_gate=-.012,
            price_scale=int(item["priceScale"]) if "priceScale" in item else None)
        value["actions"] = dict(adds=schedule(3, 3), exits=schedule(17, 17), stops=schedule(31, 31))
        result[f"{kind}-{side}"] = value
    return sources, result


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
            observed = (len(series["trades"]), sum(t["reason"] == "SIGNAL" for t in series["trades"]),
                        sum(t["reason"] == "STOP" for t in series["trades"]), series["signalStopExits"],
                        series["blockedTakeSignals"])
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
