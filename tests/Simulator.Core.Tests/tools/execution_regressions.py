"""Freeze the execution regressions in the pinned Python test matrix."""

import argparse
import ast
from collections import Counter
from copy import deepcopy
from pathlib import Path
import subprocess
import tempfile

import grid_oracle
from partial_replay import prepare as prepare_partial
from s01_replay import ORACLE_SHA, ROOT, extract_oracle, sha256, use_oracle, write_json
from signal_replay import prepare as prepare_actions


METHODS = {
    "test_next_open_mark_revalues_old_quantity_before_signal_add": "mark-before-add",
    "test_opening_fixed_take_uses_trade_close_for_veles_mpu_in_full_candle": "opening-take-mpu",
    "test_resting_take_precedes_signal_add_at_next_open": "opening-take-before-add",
    "test_full_candle_limit_entry_can_fill_tp1_and_break_even_in_the_same_minute": "limit-tp1-break-even",
    "test_direction_mode_exit_and_market_execution_matrix": "matrix",
    "test_stop_waits_for_full_grid_then_wins_over_take_profit": "filled-grid-stop",
    "test_resting_take_executes_before_a_signal_add_at_the_same_close": "closing-take-before-add",
}
STATISTICS = {
    "mark-before-add", "opening-take-mpu", "opening-take-before-add",
}


def input_value(data, signals, exits, cfg, start, end, extra):
    rows, marks, funding, instrument = data
    lot = instrument["lotSizeFilter"]
    exit_kind = cfg["exit"]
    grid = dict(mode=cfg["mode"], offsets=cfg["offsets"], weights=cfg["weights"],
                oneFill=cfg.get("one_fill", False), maxRestingLimits=cfg.get("max_resting_limits"),
                pullUp=cfg.get("pull_up"), limitEntryPriority=cfg.get("limit_entry_priority", "pull_up"),
                limitRounding=cfg.get("limit_rounding"), allowEntryOnExitBar=cfg["allow_entry_on_exit_bar"])
    options = dict(budget=cfg["deposit_usdt"], leverage=cfg["leverage"], makerFee=cfg["maker_fee"],
                   takerFee=cfg["taker_fee"], takeProfit=cfg["pnl"] or 0, side="LONG" if cfg["side"] == 1 else "SHORT",
                   calculation="Full Candle" if extra.get("full_candle") else "Candle",
                   exit=exit_kind, nextOpen=cfg.get("next_open", False), firstOrderOffset=cfg.get("first_order_offset", 0),
                   stop=cfg["stop"], reinvest=cfg["reinvest"], slippage=cfg["slippage"], grid=grid,
                   stopBasis=cfg.get("stop_basis", "anchor_additive"), stopClose=cfg.get("stop_close", False),
                   signalTakeThreshold=cfg["pnl"] if exit_kind == "signal" else None,
                   signalStop=cfg.get("signal_stop"))
    if exit_kind == "partial":
        options["partialExit"] = dict(takes=cfg["take_profits"], breakEven=cfg.get("break_even"))
    return dict(trade=[row[:5] for row in rows], mark=marks, funding=funding, signals=sorted(signals),
                startMs=start, endMs=end, options=options,
                instrument=dict(priceTick=float(instrument["priceFilter"]["tickSize"]),
                                quantityStep=float(lot["qtyStep"]), minimumQuantity=float(lot["minOrderQty"]),
                                minimumNotional=float(lot.get("minNotionalValue", 0))),
                actions=dict(adds=sorted(extra.get("add_events") or ()), exits=sorted(exits.get(exit_kind) or ()),
                             stops=sorted(extra.get("stop_events") or ())))


def collect(simulate):
    path = "tests/v2/test_simulator_execution.py"
    source = subprocess.check_output(["git", "show", f"{ORACLE_SHA}:{path}"], cwd=ROOT, text=True, encoding="utf-8")
    syntax = ast.parse(source, path)
    namespace = {"__name__": "pinned_execution_tests"}
    exec(compile(syntax, path, "exec"), namespace)
    classes = [namespace[node.name] for node in syntax.body if isinstance(node, ast.ClassDef)]
    cases = []
    counts = Counter()

    def capture(data, signals, exits, cfg, start, end, **extra):
        value = deepcopy(input_value(data, signals, exits, cfg, start, end, extra))
        observed = simulate(data, signals, exits, cfg, start, end, **extra)
        counts[label] += 1
        if label == "matrix":
            options = value["options"]
            execution = "next-open" if options["nextOpen"] else "close"
            name = "-".join((label, options["side"], options["grid"]["mode"], options["exit"], execution))
        else:
            name = f"{label}-{counts[label]:02d}"
        prepared, actions = prepare_partial(value) if cfg["exit"] == "partial" else prepare_actions(value)
        item = dict(name=name, input=value, expected=grid_oracle.expected(prepared, simulate, actions))
        if label in STATISTICS:
            result = observed[0]
            item["statistics"] = dict(equityDrawdown=result["equity_dd"], tradeMpu=result["mpu"],
                                      netMarkMpu=result["net_floating_mpu"], minuteCloseMpu=result["minute_close_mpu_usdt"])
            if label == "opening-take-mpu":
                item["statistics"]["closedTradeMpu"] = [trade["mpu"] for trade in observed[1]]
        cases.append(item)
        return observed

    namespace["simulate"] = capture
    for method, label in METHODS.items():
        owner, = [cls for cls in classes if hasattr(cls, method)]
        getattr(owner(), method)()
    if counts["matrix"] != 36 or len({item["name"] for item in cases}) != len(cases):
        raise ValueError("Incomplete matrix or duplicate regression ID")
    return cases


def generate(target):
    target.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory() as work:
        root = Path(work)
        extract_oracle(root)
        cases = collect(use_oracle(root))
    path = target / "small.json"
    write_json(path, cases)
    write_json(target / "manifest.json", dict(pythonCommit=ORACLE_SHA, fixtureSha256={path.name: sha256(path)}))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", required=True, type=Path)
    generate(parser.parse_args().out)
