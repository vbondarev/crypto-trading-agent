"""Capture S02.04 evidence from the original Python execution frames."""

from datetime import datetime
import inspect
import math
import sys

from money_replay import prepare as prepare_money
from s01_replay import MINUTE, epoch


def prepare(value):
    data, signals, cfg, start, end = prepare_money(value)
    options = value["options"]
    grid = options["grid"]
    offsets, weights = grid["offsets"], grid["weights"]
    if not offsets or offsets[0] != 0 or len(offsets) != len(weights):
        raise ValueError("Invalid grid shape")
    if (not all(math.isfinite(x) and x >= 0 for x in offsets)
            or any(a > b for a, b in zip(offsets, offsets[1:]))
            or not all(math.isfinite(x) and x > 0 for x in weights)):
        raise ValueError("Invalid grid offsets or weights")
    first = options.get("firstOrderOffset", 0)
    pull_up, resting = grid.get("pullUp"), grid.get("maxRestingLimits")
    if (not math.isfinite(first) or first < 0 or (cfg["side"] == 1 and first >= 1)
            or grid.get("mode", "SIMPLE") not in ("SIMPLE", "CUSTOM")
            or grid.get("limitEntryPriority", "pull_up") not in ("fill", "pull_up")
            or (pull_up is not None and (not math.isfinite(pull_up) or pull_up <= 0))
            or (resting is not None and (type(resting) is not int or resting < 1))):
        raise ValueError("Invalid grid settings")
    full_candle = options.get("calculation", "Full Candle") == "Full Candle"
    if options.get("calculation", "Full Candle") not in ("Full Candle", "Candle"):
        raise ValueError("Expected a candle calculation")
    cfg.update(mode=grid.get("mode", "SIMPLE"), offsets=offsets[:], weights=weights[:],
               first_order_offset=first, pull_up=pull_up, max_resting_limits=resting,
               limit_entry_priority=grid.get("limitEntryPriority", "pull_up"),
               limit_rounding=grid.get("limitRounding"), one_fill=grid.get("oneFill", False),
               allow_entry_on_exit_bar=grid.get("allowEntryOnExitBar", False),
               next_open=options.get("nextOpen", True))
    scale = value["instrument"].get("priceScale")
    if scale is not None:
        data[3]["priceScale"] = scale
    return data, signals, cfg, start, end, full_candle


def replay(prepared, simulate):
    data, signals, cfg, start, end, full_candle = prepared
    minutes = []
    result, trades, curve = simulate(data, signals, {}, cfg, start, end, full_candle=full_candle,
                                     on_minute=lambda *point: minutes.append(point))
    return result, trades, curve, minutes


# These sites run after the compared operands are established. Each must occur once in the pinned source.
SITES = {
    "plan": "orders.append((order_price, quantity))",
    "placed": "pending = dict(signal_ms=stamp, reference=reference, orders=orders,",
    "reject": "if len(rejects) > rejection_count:",
    "market": "position = open_position(stamp, price, orders, allocations, fee, market_reference=reference)",
    "limit": "ambiguous_entries += ambiguous",
    "first": "filled_limit_entry = True",
    "add": "position['fees']+=fee;fees+=fee",
    "opening_exit": "apply_exit(target, 'TP', maker, quantity, close_t)",
    "take": "budget+=max(0,net_ex)*reinvest",
    "funding": "position['funding'] += payment",
    "busy": "if close_t == diagnose_at and pending is not None:",
    "blocked": "missed+=1;blocked_reentries+=1",
    "deferred": "defer(close_t, 'entry')",
    "minute": "if on_minute is not None:",
}


def observe(prepared, simulate):
    lines, first = inspect.getsourcelines(simulate)
    points = {}
    for key, statement in SITES.items():
        matches = [first + i for i, line in enumerate(lines) if line.strip() == statement]
        if len(matches) != 1:
            raise ValueError(f"Unexpected Python source at {key}")
        points[matches[0]] = key

    events, signals, states = [], [], []
    submissions = set()
    cfg = prepared[2]

    def event(kind, stamp, **fields):
        events.append(dict(kind=kind, timeMs=stamp, **fields))

    def signal(stamp, reason):
        signals.append(dict(timeMs=stamp, reason=reason))

    def trace(frame, action, arg):
        if frame.f_code.co_filename != simulate.__code__.co_filename:
            return None
        if frame.f_code.co_name not in ("simulate", "place_entry", "apply_exit", "settle_funding"):
            return None
        if action != "line" or frame.f_lineno not in points:
            return trace
        name, v = points[frame.f_lineno], frame.f_locals
        if name == "plan":
            rejected = len(v["rejects"]) > v["rejection_count"] and v["rejects"][-1]["order"] == v["index"]
            event("plan", v["stamp"], order=v["index"], rawPrice=v["unrounded_price"], price=v["order_price"],
                  quantity=v["quantity"], reference=v["reference"], rejected=rejected)
        elif name == "placed" and v["stamp"] not in submissions:
            submissions.add(v["stamp"])
            price, quantity = v["orders"][0]
            event("placed", v["stamp"], price=price, quantity=quantity,
                  reference=v["reference"], pullUpPrice=v["pull_up_price"])
            signal(v["stamp"], "limit_entry_submitted")
        elif name == "reject" and len(v["rejects"]) > v["rejection_count"]:
            signal(v["stamp"], "grid_rejected")
        elif name == "market":
            stamp = v["stamp"]
            event("fill", stamp, order=0, price=v["order_price"], quantity=v["quantity"], fee=v["fee"],
                  decision="market", signalMs=stamp, barStartMs=stamp if cfg["next_open"] else stamp - MINUTE)
            signal(stamp, "opened")
        elif name == "limit":
            event("limit", v["close_t"], decision=v["outcome"], ambiguous=v["ambiguous"],
                  signalMs=v["pending"]["signal_ms"], barStartMs=v["t"])
        elif name == "first":
            event("fill", v["close_t"], order=0, price=v["price"], quantity=v["quantity"], fee=v["fee"],
                  decision="limit", signalMs=v["pending"]["signal_ms"], barStartMs=v["t"])
        elif name == "add":
            event("fill", v["close_t"], order=v["position"]["filled"] - 1, price=v["p"], quantity=v["q"],
                  fee=v["fee"], decision="add", signalMs=v["position"]["signal_ms"], barStartMs=v["t"])
        elif name == "take":
            caller = frame.f_back
            phase = "open" if points.get(caller.f_lineno) == "opening_exit" else "range"
            event("take", v["close_t"], price=v["fill"], quantity=v["exit_quantity"], fee=v["fee"],
                  decision=phase, signalMs=v["position"]["signal_ms"], barStartMs=caller.f_locals["t"])
        elif name == "funding":
            event("funding", v["stamp"], price=v["mark_open"], quantity=v["position"]["q"],
                  signalMs=v["position"]["signal_ms"], barStartMs=v["stamp"], fundingPayment=v["payment"])
        elif name == "busy":
            signal(v["close_t"], "limit_entry_pending" if v["pending"] else "position_open")
        elif name == "blocked":
            signal(v["close_t"], "same_bar_reentry_blocked")
        elif name == "deferred":
            signal(v["close_t"], "next_open_outside_window")
        elif name == "minute":
            position = v["position"]
            filled = position["filled"] if position else 0
            states.append(dict(funding=v["fund"], budget=v["budget"], filledOrders=filled,
                               activeOrders=v["active_order_end"] - filled if position else 0,
                               signal=position["signal_ms"] if position else None,
                               nextPrice=position["orders"][filled][0] if position and filled < len(position["orders"])
                               else None))
        return trace

    previous = sys.gettrace()
    try:
        sys.settrace(trace)
        result = replay(prepared, simulate)
    finally:
        sys.settrace(previous)
    if result != replay(prepared, simulate):
        raise ValueError("Trace changed the Python result")
    return result, events, signals, states


def close_summary(output):
    result, trades, _, minutes = output
    return dict(count=len(minutes), closed=len(trades), totalNet=result["total_net"], funding=result["funding"],
                finalBudget=result["budget_final"], fees=result["fees"], missed=result["missed"],
                cancellations=result.get("pull_up_cancellations", 0), ambiguous=result.get("ambiguous_limit_entries", 0))


def expected(prepared, simulate):
    output, events, signals, states = observe(prepared, simulate)
    result, trades, _, minutes = output
    fills, payments, takes = {}, {}, []
    for event in events:
        if event["kind"] == "fill":
            fills.setdefault(event["signalMs"], []).append(event["fee"])
        elif event["kind"] == "funding":
            payments.setdefault(event["signalMs"], []).append(event["fundingPayment"])
        elif event["kind"] == "take":
            takes.append(event)
    side = "LONG" if prepared[2]["side"] == 1 else "SHORT"
    journal = []
    for deal, take in zip(trades, takes, strict=True):
        commission = sum(fills[take["signalMs"]])
        if not math.isclose(commission + take["fee"], deal["fees"], abs_tol=1e-9, rel_tol=0):
            raise ValueError("Commissions differ from Python trade ledger")
        journal.append(dict(entryMs=epoch(deal["entry_utc"]), exitMs=epoch(deal["exit_utc"]), side=side,
                            reason=deal["exit_reason"], filledOrders=deal["filled"], entryPrice=deal["average_entry"],
                            exitPrice=deal["exit_price"], quantity=deal["quantity"], pricePnl=deal["price_pnl"],
                            entryFee=commission, exitFee=take["fee"], net=deal["net"], funding=deal["funding"]))
    position = None
    if left := result["open_position"]:
        state = states[-1]
        entry_fee = sum(fills[state["signal"]])
        position = dict(entryMs=epoch(left["entry_utc"]), entryPrice=left["average_entry"], quantity=left["quantity"],
                        net=left["net"], entryFee=entry_fee, funding=sum(payments.get(state["signal"], [])),
                        filledOrders=left["filled"], nextOrderPrice=state["nextPrice"],
                        activeOrders=state["activeOrders"])
    if not math.isclose(sum(sum(legs) for legs in fills.values()) + sum(x["fee"] for x in takes),
                        result["fees"], abs_tol=1e-9, rel_tol=0):
        raise ValueError("Commissions differ from Python total")
    pending = None
    if left := result.get("pending_entry"):
        pending = dict(signalMs=epoch(left["signal_utc"]), reference=left["reference_price"],
                       limitPrice=left["limit_price"], quantity=left["quantity"], pullUpPrice=left["pull_up_price"])
    if len(signals) != result["raw_entry_signals"]:
        raise ValueError("Captured signal count differs from Python")
    snapshots = [dict(timeMs=t, equity=e, realized=r, quantity=q, markPrice=m,
                      **{k: state[k] for k in ("funding", "budget", "filledOrders", "activeOrders")})
                 for (t, e, r, q, m), state in zip(minutes, states, strict=True)]
    series = dict(side=side, trades=journal, position=position, signals=signals, minutes=snapshots,
                  fees=result["fees"], realized=result["realized_net"], totalNet=result["total_net"],
                  funding=result["funding"], finalBudget=result["budget_final"], missed=result["missed"],
                  sameBarReentriesBlocked=result["same_bar_reentries_blocked"], pending=pending,
                  pullUpCancellations=result.get("pull_up_cancellations", 0),
                  ambiguousLimitEntries=result.get("ambiguous_limit_entries", 0),
                  rejectedOrders=[dict(timeMs=epoch(x["t"]), order=x["order"], quantity=x["quantity"])
                                  for x in result["rejected"]])
    return dict(series=series, events=events)
