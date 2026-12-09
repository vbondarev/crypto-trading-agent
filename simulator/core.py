"""Coin-independent one-position linear USDT replay. Explicit sizing and costs."""
import bisect
import math
from decimal import Decimal, ROUND_CEILING
from .indicators import iso, MINUTE, validate_window


def validate_config(cfg):
    for key in ('deposit_usdt','leverage','maker_fee','taker_fee','offsets','weights','mode','side','exit','stop','slippage','reinvest','allow_entry_on_exit_bar'):
        if key not in cfg: raise ValueError('Missing engine parameter: '+key)
    partial = cfg['exit'] == 'partial'
    if not partial and 'pnl' not in cfg:
        raise ValueError('Missing engine parameter: pnl')
    pnl = cfg.get('pnl')
    if cfg['exit'] == 'fixed' and pnl is None:
        raise ValueError('Fixed take-profit requires a numeric pnl target')
    for key in ('deposit_usdt','leverage','maker_fee','taker_fee','slippage','reinvest'):
        if not math.isfinite(cfg[key]): raise ValueError('Non-finite engine parameter: '+key)
    if pnl is not None and not math.isfinite(pnl):
        raise ValueError('Non-finite engine parameter: pnl')
    if cfg['side'] not in (-1,1) or cfg['mode'] not in ('SIMPLE','CUSTOM','SIGNAL'):
        raise ValueError('Invalid direction or mode')
    if not cfg['deposit_usdt']>0 or not cfg['leverage']>0:
        raise ValueError('Sizing must be positive')
    if len(cfg['offsets'])!=len(cfg['weights']) or not cfg['weights'] or min(cfg['weights'])<=0:
        raise ValueError('Invalid grid weights')
    if cfg['offsets'][0]!=0 or any(b<a for a,b in zip(cfg['offsets'],cfg['offsets'][1:])):
        raise ValueError('Grid offsets must start at zero and be monotone')
    if min(cfg['maker_fee'],cfg['taker_fee'],pnl if pnl is not None else 0)<0:
        raise ValueError('Negative cost or profit threshold')
    if cfg['stop'] is not None and cfg['stop']<=0:
        raise ValueError('Stop must be positive or null')
    if not isinstance(cfg['allow_entry_on_exit_bar'],bool):
        raise ValueError('Entry/exit event ordering must be explicit')
    resting_limit = cfg.get('max_resting_limits')
    if resting_limit is not None and (type(resting_limit) is not int or resting_limit < 1):
        raise ValueError('Maximum resting limits must be a positive integer')
    first_offset = cfg.get('first_order_offset', 0)
    if (type(first_offset) not in (int, float) or not math.isfinite(first_offset)
            or first_offset < 0 or (cfg['side'] == 1 and first_offset >= 1)):
        raise ValueError('First order offset must be a nonnegative fraction below 1 for LONG')
    pull_up = cfg.get('pull_up')
    if pull_up is not None and (type(pull_up) not in (int, float)
                                or not math.isfinite(pull_up) or pull_up <= 0):
        raise ValueError('Pull-up must be a positive fraction or null')
    if cfg.get('limit_entry_priority', 'pull_up') not in ('fill', 'pull_up'):
        raise ValueError('Limit entry priority must be fill or pull_up')
    if partial or 'take_profits' in cfg or cfg.get('break_even') is not None:
        _validate_partial_exit(cfg)
    signal_stop = cfg.get('signal_stop')
    if signal_stop is not None:
        if not isinstance(signal_stop, dict) or set(signal_stop) != {'offset'}:
            raise ValueError('Signal stop requires an offset from the average price')
        offset = signal_stop['offset']
        if offset is not None and (not _is_fraction(offset) or offset == 0):
            raise ValueError('Signal stop offset must be a signed nonzero fraction or null')


def _is_fraction(value):
    return type(value) in (int, float) and math.isfinite(value) and -1 < value < 1


def _validate_partial_exit(cfg):
    if cfg['exit'] != 'partial':
        raise ValueError('Take-profit levels and break-even require partial exit mode')
    orders = cfg.get('take_profits')
    if not isinstance(orders, list) or not 1 <= len(orders) <= 40:
        raise ValueError('Partial exit requires one to 40 take-profit levels')
    offset = 0
    shares = []
    for order in orders:
        if not isinstance(order, dict) or set(order) != {'offset', 'share'}:
            raise ValueError('Each take-profit level requires an offset and a share')
        if not _is_fraction(order['offset']) or order['offset'] <= offset:
            raise ValueError('Take-profit offsets must be positive and strictly increasing')
        share = order['share']
        if type(share) not in (int, float) or not 0 < share <= 1:
            raise ValueError('Take-profit shares must be positive fractions')
        offset = order['offset']
        shares.append(share)
    if not math.isclose(math.fsum(shares), 1, abs_tol=1e-9, rel_tol=0):
        raise ValueError('Take-profit shares must total one')
    break_even = cfg.get('break_even')
    if break_even is not None and (
        len(orders) < 2 or not isinstance(break_even, dict)
        or set(break_even) != {'basis', 'offset'}
        or break_even['basis'] not in ('average', 'take_profit')
        or not _is_fraction(break_even['offset'])
    ):
        raise ValueError('Break-even requires multiple takes, a valid basis and a signed offset')

def step(v,size,up=False):
    return (math.ceil(v/size-1e-9) if up else math.floor(v/size+1e-9))*size

def _position_snapshot(position):
    if position is None:
        return None
    filled = position['filled']
    return dict(entry_utc=iso(position['entry_ms']), filled=filled,
                grid_size=len(position['orders']), quantity=position['q'],
                average_entry=position['cost']/position['q'],
                next_order_price=(position['orders'][filled][0]
                                  if not position.get('averaging_cancelled')
                                  and filled < len(position['orders']) else None))


def _open_position(entry_ms, anchor, orders, allocations, fee, *, signal_ms=None):
    price, quantity = orders[0]
    return dict(entry_ms=entry_ms, signal_ms=entry_ms if signal_ms is None else signal_ms,
                anchor=anchor, last_fill=price, q=quantity,
                cost=price*quantity, orders=orders, allocation=allocations, filled=1,
                fees=fee, funding=0., mpu=0.)


def _pending_entry_snapshot(pending):
    if pending is None:
        return None
    price, quantity = pending['orders'][0]
    return dict(signal_utc=iso(pending['signal_ms']), reference_price=pending['reference'],
                limit_price=price, quantity=quantity, pull_up_price=pending['pull_up_price'])


def _limit_entry_outcome(pending, side, bar, priority, *, full_candle):
    _, open_price, high, low, close = bar
    limit_price = pending['orders'][0][0]
    pull_up_price = pending['pull_up_price']
    if side * (open_price - limit_price) <= 0:
        return 'fill', False
    if not full_candle and pull_up_price is not None and side * (open_price - pull_up_price) >= 0:
        return 'pull_up', False

    adverse, favorable = (low, high) if side == 1 else (high, low)
    hit_limit = side * (adverse - limit_price) <= 0
    pull_up_trigger = close if full_candle else favorable
    hit_pull_up = pull_up_price is not None and side * (pull_up_trigger - pull_up_price) >= 0
    # Full Candle matches the pending limit during the minute before checking pull-up at the close.
    if not full_candle and hit_limit and hit_pull_up:
        return priority, True
    if hit_limit:
        return 'fill', False
    if hit_pull_up:
        return 'pull_up', False
    return 'waiting', False


def _take_precedes_stop(ticks, take, stop):
    take, stop = Decimal(str(take)), Decimal(str(stop))
    first_take = None
    for stamp, price in ticks:
        if price <= stop:
            return first_take is not None and first_take < stamp
        if first_take is None and price >= take:
            first_take = stamp
    return False


def simulate(data,events,exits,cfg,start,end, *, on_minute=None, add_events=None,
             diagnose_at=None, track_retention=False, on_trade_value=None,
             stop_events=None, full_candle=False, track_reference_mpu=False, trade_ticks=None):
    validate_config(cfg)
    validate_window(start, end)
    maker,taker=cfg['maker_fee'],cfg['taker_fee']
    rows,marks,funding,instrument=data
    timestamps=[r[0] for r in rows]
    first=bisect.bisect_left(timestamps,start);last=bisect.bisect_left(timestamps,end)
    price_increment = Decimal(str(instrument['priceFilter']['tickSize']))
    tick = float(price_increment)
    tick_places = max(0, -price_increment.normalize().as_tuple().exponent)
    qty_step = float(instrument['lotSizeFilter']['qtyStep'])
    min_qty=float(instrument['lotSizeFilter']['minOrderQty']);min_notional=float(instrument['lotSizeFilter'].get('minNotionalValue',0))
    side=cfg['side'];slip=cfg['slippage'];reinvest=cfg['reinvest']
    offsets=cfg['offsets'];weights=cfg['weights']
    mode=cfg['mode'];exit_kind=cfg['exit'];gate=cfg.get('pnl')
    stop=cfg['stop'];budget=cfg['deposit_usdt'];position=None;realized=0.;peak=0.;dd=0.;mpu=0.;net_mpu=0.;max_notional=0.
    minute_close_mpu = 0.0
    if track_reference_mpu:
        # Keep the comparison basis exact while the execution engine uses floats.
        decimal_qty_step = Decimal(str(instrument['lotSizeFilter']['qtyStep']))
        decimal_side = int(side)
        market_fill_factor = 1 + decimal_side * Decimal(str(slip))
        reference_loss = reference_notional = Decimal(0)
        mpu_quantity = mpu_cost = mpu_partial_gross = Decimal(0)
        mpu_full_quantity = mpu_full_cost = Decimal(0)
    partial_exit = exit_kind == 'partial'
    same_minute_short_tp2 = full_candle and side == -1 and partial_exit
    takes = cfg.get('take_profits')
    break_even = cfg.get('break_even')
    signal_stop = cfg.get('signal_stop')
    if (stop_events is not None) != (signal_stop is not None):
        raise ValueError('Signal stop configuration and stop events must be supplied together')
    partial_take_fills = 0
    blocked_take_profit_signals = 0
    stop_exits_after_blocked_take_profit = 0
    rejected_take_levels = set()
    trades=[];curve=[];entries=0;missed=0;rejects=[];fund=0.;fees=0.;occupied=0;loss_streak=0;max_streak=0;blocked_reentries=0
    if add_events is None:
        add_events=exits.get(cfg.get('add'),set())
    resting_limit=cfg.get('max_resting_limits')
    first_offset = cfg.get('first_order_offset', 0)
    short_custom_limit_entry = side == -1 and mode == 'CUSTOM' and first_offset > 0
    pull_up = cfg.get('pull_up')
    limit_priority = cfg.get('limit_entry_priority', 'pull_up')
    pending = None
    active_order_end = 0
    pull_up_cancellations = ambiguous_entries = 0
    diagnostic = None
    next_open = cfg.get('next_open')
    stop_close = cfg.get('stop_close')
    tick_tie_break = (trade_ticks if full_candle and side == 1 and exit_kind == 'fixed'
                      and not stop_close and signal_stop is None else None)
    signal_take = exit_kind not in ('fixed', 'partial', 'reference')
    take_events = exits.get(exit_kind, ())
    next_open_deferrals = []
    deferred_entries = 0
    signal_exit_cancellations = []
    rejected_adds = []
    opening_add = None
    net_open = 0.
    last_funding_stamp = None

    def decimal_quantity(quantity):
        # Filled quantities are whole lots; discard float noise from step().
        return round(quantity / qty_step) * decimal_qty_step

    def add_mpu_fill(price, quantity):
        nonlocal mpu_quantity, mpu_cost, mpu_full_quantity, mpu_full_cost
        exact_quantity = decimal_quantity(quantity)
        fill_cost = price * exact_quantity
        mpu_quantity += exact_quantity
        mpu_cost += fill_cost
        mpu_full_quantity += exact_quantity
        mpu_full_cost += fill_cost

    def open_position(stamp, price, orders, allocations, fee, *, signal_ms=None, market_reference=None):
        nonlocal mpu_quantity, mpu_cost, mpu_partial_gross, mpu_full_quantity, mpu_full_cost
        if track_reference_mpu:
            mpu_quantity = mpu_cost = mpu_partial_gross = Decimal(0)
            mpu_full_quantity = mpu_full_cost = Decimal(0)
            fill_price = (Decimal(str(price)) if market_reference is None
                          else Decimal(str(market_reference)) * market_fill_factor)
            add_mpu_fill(fill_price, orders[0][1])
        return _open_position(stamp, price, orders, allocations, fee, signal_ms=signal_ms)

    def record_minute_close(price, *, short_break_even=False):
        nonlocal minute_close_mpu, reference_loss, reference_notional
        floating = side * (position['q'] * price - position['cost'])
        minute_close_mpu = min(minute_close_mpu, floating + position.get('partial_gross', 0.))
        if track_reference_mpu:
            close_price = Decimal(str(price))
            loss = decimal_side * (mpu_cost - mpu_quantity * close_price) - mpu_partial_gross
            notional = mpu_cost
            if short_break_even:
                # Veles also values the full position acquired before the partial takes.
                full_loss = mpu_full_quantity * close_price - mpu_full_cost
                if full_loss > loss:
                    loss, notional = full_loss, mpu_full_cost
            if loss > reference_loss:
                reference_loss, reference_notional = loss, notional

    def settle_funding(stamp, mark_open):
        nonlocal fund, last_funding_stamp
        if (position is None or stamp == last_funding_stamp or stamp not in funding
                or position.get('funding_since', position['entry_ms']) >= stamp):
            return
        payment = -side * position['q'] * mark_open * funding[stamp]
        position['funding'] += payment
        fund += payment
        last_funding_stamp = stamp

    def round_price(value, up=False):
        return round(step(value, tick, up), tick_places)

    use_last_fill = mode == 'SIGNAL' or cfg.get('stop_basis') == 'last_fill_percent'
    stop_basis = 'last_fill_percent' if use_last_fill else 'anchor_additive'

    def ordinary_stop():
        if stop is None or position['filled'] != len(offsets):
            return None
        if use_last_fill:
            level = position['last_fill']*(1-side*stop)
        else:
            level = position['anchor']*(1-side*(offsets[-1]+stop))
        # Veles floors ordinary stop levels to the price tick, including SHORT.
        return round_price(level)

    def resting_stop_at_open(price):
        stop_level = ordinary_stop()
        break_even_level = position.get('break_even_price')
        return ((stop_level is not None and not stop_close and side*(price-stop_level) <= 0)
                or (break_even_level is not None and side*(price-break_even_level) <= 0))

    def take_target(average):
        if partial_exit:
            offset = takes[len(position.get('partial_fills', ()))]['offset']
            # Veles floors partial targets in Full Candle, including SHORT.
            return round_price(average*(1+side*offset), side == -1 and not full_candle)
        # Floor as observed for Veles SOLUSDT LONG. Normalize the price for exact touches.
        return round_price(average*(1+side*gate))

    def take_quantity(stamp):
        quantity = position['q']
        if not partial_exit:
            return quantity
        index = len(position.get('partial_fills', ()))
        if index < len(takes)-1:
            remaining_shares = math.fsum(take['share'] for take in takes[index:])
            quantity = step(position['q']*takes[index]['share']/remaining_shares, qty_step)
        if (quantity <= 0 or quantity < min_qty-1e-12
                or (quantity < position['q'] and position['q']-quantity < min_qty-1e-12)):
            rejected_take_levels.add((position['entry_ms'], index, position['filled']))
            if stamp == diagnose_at:
                diagnostic['rejected_take_profit'] = dict(level=index+1, quantity=quantity)
            return None
        return quantity

    def marked_pnl(mark_price):
        mark_value = position['q'] * mark_price
        return (side*(mark_value-position['cost']) - position['fees']
                + position['funding'] - mark_value*taker)

    def record_open(trade_open, mark_open):
        nonlocal peak
        # The opening valuation is known to precede later touches in this candle.
        peak = max(peak, realized + marked_pnl(mark_open))
        record_adverse(trade_open, mark_open)

    def record_adverse(price, mark_price):
        nonlocal mpu, net_mpu, max_notional, dd
        quantity, cost = position['q'], position['cost']
        floating = side*(quantity*price-cost)
        mark_floating = marked_pnl(mark_price)
        position['mpu'] = min(position['mpu'], floating+position.get('partial_gross', 0.))
        mpu = min(mpu, position['mpu'])
        net_mpu = min(net_mpu, mark_floating+position.get('partial_net', 0.))
        max_notional = max(max_notional, cost)
        dd = max(dd, peak-(realized+mark_floating))

    def observe_next_open(stamp, closing_mark, trade_open, mark_open):
        nonlocal peak
        peak = max(peak, realized + marked_pnl(closing_mark))
        settle_funding(stamp, mark_open)
        record_open(trade_open, mark_open)

    def defer(stamp, action):
        event = dict(t=iso(stamp), action=action)
        next_open_deferrals.append(event)
        if stamp == diagnose_at:
            diagnostic.setdefault('next_open_deferrals', []).append(event)

    def apply_exit(fill, reason, exit_fee_rate, exit_quantity, close_t):
        nonlocal position, realized, fees, budget, partial_take_fills, active_order_end
        nonlocal loss_streak, max_streak, stop_exits_after_blocked_take_profit
        nonlocal mpu_quantity, mpu_cost, mpu_partial_gross
        q, cost = position['q'], position['cost']
        avg = cost/q
        partial_fills = position.get('partial_fills', ())
        fraction = exit_quantity/q
        exit_cost = cost*fraction
        entry_fees = position['fees']*fraction
        exit_funding = position['funding']*fraction
        fee=exit_quantity*fill*exit_fee_rate;fees+=fee
        price_pnl=side*(exit_quantity*fill-exit_cost);total_fees=entry_fees+fee
        net_ex=price_pnl-total_fees;net=net_ex+exit_funding;realized+=net
        if partial_exit:
            leg = dict(utc=iso(close_t), reason=reason, price=fill, quantity=exit_quantity,
                       notional=exit_cost, price_pnl=price_pnl, fees=total_fees,
                       funding=exit_funding, net=net)
        if exit_quantity < q:
            partial_take_fills += 1
            if track_reference_mpu:
                exact_quantity = decimal_quantity(exit_quantity)
                allocated_cost = mpu_cost * exact_quantity / mpu_quantity
                mpu_partial_gross += decimal_side * (Decimal(str(fill)) * exact_quantity - allocated_cost)
                mpu_quantity -= exact_quantity
                mpu_cost -= allocated_cost
            position['partial_net'] = position.get('partial_net', 0.) + net
            position['partial_gross'] = position.get('partial_gross', 0.) + price_pnl
            position['q'] -= exit_quantity
            position['cost'] -= exit_cost
            position['fees'] -= entry_fees
            position['funding'] -= exit_funding
            if break_even is not None:
                basis = (partial_fills[-1]['price']
                         if break_even['basis'] == 'take_profit' and partial_fills else avg)
                # Veles floors the SHORT break-even level in Full Candle.
                position['break_even_price'] = round_price(basis*(1+side*break_even['offset']),
                                                          side == -1 and not full_candle)
                position['averaging_cancelled'] = True
                active_order_end = position['filled']
            position.setdefault('partial_fills', []).append(leg)
        else:
            if partial_fills:
                price_pnl += sum(item['price_pnl'] for item in partial_fills)
                total_fees += sum(item['fees'] for item in partial_fills)
                exit_funding += sum(item['funding'] for item in partial_fills)
                q += sum(item['quantity'] for item in partial_fills)
                cost += sum(item['notional'] for item in partial_fills)
                avg = cost/q
                net_ex=price_pnl-total_fees
                net += position['partial_net']
            budget+=max(0,net_ex)*reinvest
            loss_streak=loss_streak+1 if net<0 else 0;max_streak=max(max_streak,loss_streak)
            trade = dict(entry_utc=iso(position['entry_ms']),exit_utc=iso(close_t),duration_hours=(close_t-position['entry_ms'])/3600000,
                         filled=position['filled'],average_entry=avg,exit_price=fill,quantity=q,notional=cost,
                         price_pnl=price_pnl,fees=total_fees,funding=exit_funding,net=net,mpu=position['mpu'],exit_reason=reason)
            if partial_exit:
                trade['exit_fills'] = [*partial_fills, leg]
            if track_retention:
                best = max(position.get('peak_net', net), net)
                trade.update(signal_ms=position['signal_ms'], exit_ms=close_t,
                             peak_net_usdt=best, peak_giveback_usdt=best-net)
            if on_trade_value is not None:
                on_trade_value(close_t, net)
            trades.append(trade)
            if position.get('take_profit_blocked') and reason in ('STOP', 'BREAK_EVEN', 'SIGNAL_STOP'):
                stop_exits_after_blocked_take_profit += 1
            position = None

    def apply_signal_add(stamp, market_price, *, opening_minute=None):
        nonlocal fees, active_order_end, max_notional
        order = position['filled']
        price = market_price * (1 + side * slip)
        quantity = step(position['allocation'][order]/price, qty_step)
        notional = price*quantity
        minimums_failed = []
        if quantity < min_qty:
            minimums_failed.append('quantity')
        if notional < min_notional:
            minimums_failed.append('notional')
        trace_stamp = stamp if opening_minute is None else opening_minute
        if minimums_failed:
            rejection = dict(
                t=iso(stamp), order=order, threshold_price=position['orders'][order][0],
                price=price, quantity=quantity, notional=notional, min_qty=min_qty,
                min_notional=min_notional, minimums_failed=minimums_failed,
                protection=dict(ordinary_stop=ordinary_stop(),
                                break_even=position.get('break_even_price'),
                                signal_stop_configured=signal_stop is not None),
            )
            rejected_adds.append(rejection)
            if trace_stamp == diagnose_at:
                diagnostic['rejected_add'] = rejection
            return False
        fee = notional*taker
        position['q'] += quantity
        position['cost'] += notional
        if track_reference_mpu:
            add_mpu_fill(Decimal(str(market_price)) * market_fill_factor, quantity)
        position['filled'] += 1
        active_order_end = min(len(offsets), position['filled'] + (resting_limit or len(offsets)))
        position['last_fill'] = price
        position['fees'] += fee
        fees += fee
        max_notional = max(max_notional, position['cost'])
        if trace_stamp == diagnose_at:
            if opening_minute is None:
                diagnostic['exit_check'].update(adds_in_minute=1, position_after_adds=_position_snapshot(position))
            diagnostic['signal_add_fill'] = dict(price=price, quantity=quantity)
            if opening_minute is not None:
                diagnostic['signal_add_fill']['signal_utc'] = iso(stamp)
        return True

    def place_entry(stamp, reference):
        nonlocal position, pending, fees, active_order_end
        custom_limit_grid = full_candle and mode == 'CUSTOM' and first_offset > 0
        round_up = side == -1 and not custom_limit_grid and cfg.get('limit_rounding') != 'floor'
        if first_offset:
            unrounded_entry = reference * (1 - side * first_offset)
            price = round_price(unrounded_entry, round_up)
        else:
            unrounded_entry = price = reference * (1 + side * slip)
        # Full Candle measures each offset in a custom limit grid from the signal price.
        grid_reference = reference if custom_limit_grid else price
        allocations = [budget*cfg['leverage']*weight/sum(weights) for weight in weights]
        orders = []
        rejection_count = len(rejects)
        for index, offset in enumerate(offsets):
            unrounded_price = unrounded_entry if index == 0 else grid_reference * (1 - side * offset)
            order_price = price if index == 0 else round_price(unrounded_price, round_up)
            quantity = step(allocations[index] / unrounded_price, qty_step) if order_price > 0 else 0
            if order_price <= 0 or quantity < min_qty or order_price*quantity < min_notional:
                rejects.append(dict(t=iso(stamp), order=index, quantity=quantity))
            orders.append((order_price, quantity))
        if len(rejects) > rejection_count:
            if diagnostic is not None and stamp == diagnose_at:
                diagnostic['entry_outcome'] = 'grid_rejected'
                diagnostic['rejected_orders'] = rejects[rejection_count:]
            return
        if first_offset:
            pull_up_price = None
            if pull_up is not None:
                price_scale = instrument.get('priceScale')
                if custom_limit_grid and side == -1 and price_scale is not None:
                    # The cancellation threshold is a price comparison, independent of the order tick.
                    precision = Decimal(1).scaleb(-int(price_scale))
                    raw_pull_up = Decimal(str(reference)) * (1 - Decimal(str(pull_up)))
                    pull_up_price = float(raw_pull_up.quantize(precision, rounding=ROUND_CEILING))
                else:
                    pull_up_price = round_price(reference * (1 + side * pull_up), side == 1 or custom_limit_grid)
            pending = dict(signal_ms=stamp, reference=reference, orders=orders,
                           allocations=allocations, pull_up_price=pull_up_price)
            if stamp == diagnose_at:
                diagnostic['entry_outcome'] = 'limit_entry_submitted'
        else:
            order_price, quantity = orders[0]
            fee = order_price*quantity*taker
            fees += fee
            position = open_position(stamp, price, orders, allocations, fee, market_reference=reference)
            active_order_end = min(len(offsets), 1 + (resting_limit or len(offsets)))

    if (full_candle and next_open and not first_offset and start in events
            and first < last and timestamps[first] == start):
        entries += 1
        place_entry(start, rows[first][1])
        if position is not None:
            record_open(rows[first][1], marks[first][1])

    for idx in range(first,last):
        bar=rows[idx];mark=marks[idx];t,o,h,l,c=bar;close_t=t+MINUTE;closed_this_bar=False
        closed_by_resting_exit = False
        adverse_price = l if side == 1 else h
        market_price = c if not next_open else rows[idx+1][1] if idx+1 < last else None
        valuation_price, valuation_mark = c, mark[4]
        profit_signal = signal_take and close_t in take_events
        if close_t == diagnose_at:
            diagnostic = dict(at_utc=iso(close_t), open=o, high=h, low=l, close=c,
                              mark_close=mark[4], position_before=_position_snapshot(position),
                              position_after=None, entry_signal=close_t in events,
                              add_signal=mode=='SIGNAL' and close_t in add_events,
                              entry_outcome='no_signal', exit_check=None)
            if first_offset:
                diagnostic['pending_entry_before'] = _pending_entry_snapshot(pending)
        settle_funding(t, mark[1])
        if position:
            record_adverse(o, mark[1])
        filled_limit_entry = False
        if pending is not None:
            outcome, ambiguous = _limit_entry_outcome(pending, side, bar, limit_priority,
                                                      full_candle=full_candle)
            ambiguous_entries += ambiguous
            if close_t == diagnose_at:
                diagnostic['limit_entry_check'] = dict(outcome=outcome, ambiguous=ambiguous)
            if outcome == 'pull_up':
                pull_up_cancellations += 1
                pending = None
            elif outcome == 'fill':
                price, quantity = pending['orders'][0]
                fee = price * quantity * maker
                fees += fee
                position = open_position(close_t, price, pending['orders'], pending['allocations'],
                                         fee, signal_ms=pending['signal_ms'])
                # Matching takes place in this bar, before the next funding boundary.
                position['funding_since'] = t
                filled_limit_entry = True
                if side*(o-price) <= 0:
                    record_open(o, mark[1])
                # The first limit shares the initial resting slots. Signal adds
                # become eligible only after the minute that opened the position.
                active_order_end = 1 if mode == 'SIGNAL' else min(len(offsets), resting_limit or len(offsets))
                pending = None
        opening_take = None
        if position:
            occupied += 1
            if not filled_limit_entry and (exit_kind == 'fixed' or partial_exit):
                target = take_target(position['cost']/position['q'])
                if side*(o-target) >= 0:
                    opening_break_even = position.get('break_even_price')
                    # Full Candle gives a touched resting grid order priority over the old take.
                    limit_add_hit = (
                        full_candle and mode != 'SIGNAL' and position['filled'] < active_order_end
                        and side*(adverse_price-position['orders'][position['filled']][0]) <= 0
                    )
                    if not limit_add_hit and not resting_stop_at_open(o):
                        quantity = take_quantity(close_t)
                        if quantity is not None:
                            opening_take = dict(price=target, quantity=quantity)
                            if full_candle and exit_kind == 'fixed':
                                # Veles MPU includes the exit candle's trade close for the full position.
                                record_minute_close(c)
                            apply_exit(target, 'TP', maker, quantity, close_t)
                            closed_this_bar = position is None
                            closed_by_resting_exit = closed_this_bar and exit_kind == 'fixed' and not first_offset
                            # From the opening only the remaining quantity contributes to later risk.
                            if not closed_this_bar:
                                peak = max(peak, realized + marked_pnl(mark[1]))
                            if close_t == diagnose_at:
                                diagnostic['take_at_open'] = opening_take
                                if closed_this_bar:
                                    diagnostic['exit_check'] = dict(
                                        mode=exit_kind, exit_reason='TP', exit_price=target, exit_phase='open',
                                    )
        # Immediate resting fills settle together with the opening snapshot.
        if position and not opening_take and not filled_limit_entry and not resting_stop_at_open(o):
            peak = max(peak, realized + marked_pnl(mark[1]))
        opening_add_filled = False
        if opening_add is not None:
            stamp, add_market_price = opening_add
            opening_add = None
            if position and position['filled'] < active_order_end:
                opening_add_filled = apply_signal_add(stamp, add_market_price, opening_minute=close_t)
        if position:
            fills = int(opening_add_filled)
            while mode != 'SIGNAL' and position['filled'] < active_order_end:
                p,q=position['orders'][position['filled']]
                hit = side*(adverse_price-p) <= 0
                if not hit or (cfg.get('one_fill') and (fills or filled_limit_entry)):break
                position['q']+=q;position['cost']+=p*q;position['filled']+=1;fills+=1;position['last_fill']=p
                if track_reference_mpu:
                    add_mpu_fill(Decimal(str(p)), q)
                fee = p*q*maker
                position['fees']+=fee;fees+=fee
            # Refill slots at the end of the minute. New orders can only be
            # matched against the next minute's prices.
            if fills or filled_limit_entry:
                active_order_end = min(len(offsets), position['filled'] + (resting_limit or len(offsets)))
            q=position['q'];cost=position['cost'];avg=cost/q
            partial_fills = position.get('partial_fills', ())
            break_even_level = position.get('break_even_price')
            if opening_take and not (full_candle and len(partial_fills) == 1):
                break_even_level = opening_break_even
            stop_level = ordinary_stop()
            stop_trigger_price = c if stop_close else adverse_price
            stop_hit = stop_level is not None and side*(stop_trigger_price-stop_level) <= 0
            target=None;fill=None;reason=None;exit_fee_rate=taker
            exit_quantity = q
            signal_exit_deferred = False
            signal_hit = signal_stop is not None and close_t in stop_events
            move = side*(c/avg-1)
            signal_stop_hit = False
            if signal_hit:
                threshold = signal_stop['offset']
                signal_stop_hit = (threshold is None
                                   or (move <= threshold + 1e-12 if threshold < 0
                                       else move >= threshold - 1e-12))
            break_even_hit = (break_even_level is not None
                              and (l <= break_even_level if side == 1 else h >= break_even_level))
            ticks_prefer_take = None
            if (tick_tie_break and stop_hit and position['entry_ms'] < t and not filled_limit_entry
                    and not fills and (ticks := tick_tie_break.get(t))):
                fixed_take = take_target(avg)
                if stop_level < o < fixed_take <= h:
                    ticks_prefer_take = _take_precedes_stop(ticks, fixed_take, stop_level)
            # Veles fills a resting SHORT TP2 before an intraminute break-even touch in Full Candle.
            # TP1 must already have filled before this candle.
            if (same_minute_short_tp2 and len(takes) == 2 and len(partial_fills) == 1
                    and not opening_take and not filled_limit_entry and not fills
                    and break_even_hit and o < break_even_level and not stop_hit and not signal_stop_hit
                    and l <= (resting_tp2_price := take_target(avg))
                    and (resting_tp2_quantity := take_quantity(close_t)) is not None):
                target, exit_quantity = resting_tp2_price, resting_tp2_quantity
                fill, reason, exit_fee_rate = target, 'TP', maker
            # If two resting stops are touched, the nearer adverse level wins.
            elif break_even_hit and (not stop_hit or side*(break_even_level-stop_level) >= 0):
                fill = (min(o, break_even_level) if side == 1 else max(o, break_even_level))*(1-side*slip)
                reason = 'BREAK_EVEN'
            elif stop_hit and not ticks_prefer_take:
                fill=(c if cfg.get('stop_close') else (min(o,stop_level) if side==1 else max(o,stop_level)))*(1-side*slip)
                reason='STOP'
            elif signal_stop_hit and market_price is not None:
                fill=market_price*(1-side*slip);reason='SIGNAL_STOP'
            elif exit_kind == 'fixed' or partial_exit:
                if not opening_take or (same_minute_short_tp2 and len(partial_fills) == 1 and not signal_stop_hit):
                    target = take_target(avg)
                    # Full Candle can match a take after the first limit fill, even within this candle.
                    # Averaging still delays the recalculated target until the next minute.
                    if (not fills and (full_candle or not filled_limit_entry)
                            and (h >= target if side == 1 else l <= target)):
                        quantity = take_quantity(close_t)
                        if quantity is not None:
                            exit_quantity = quantity
                            fill, reason, exit_fee_rate = target, 'TP', maker
            elif profit_signal and not signal_stop_hit:
                if gate is not None and move < gate - 1e-12:
                    blocked_take_profit_signals += 1
                    position['take_profit_blocked'] = True
                elif market_price is None:
                    defer(close_t, 'signal_take_profit')
                    signal_exit_deferred = True
                else:
                    fill = market_price*(1-side*slip)
                    reason = 'SIGNAL'
            if fill is None and signal_stop_hit and market_price is None:
                defer(close_t, 'signal_stop')
                signal_exit_deferred = True
            if close_t == diagnose_at:
                diagnostic['exit_check'] = dict(
                    position_after_adds=_position_snapshot(position), adds_in_minute=fills,
                    mode=exit_kind, signal=profit_signal,
                    pnl_fraction=move, min_pnl_fraction=gate,
                    stop_price=stop_level, stop_hit=stop_hit, ordinary_stop_basis=stop_basis,
                    fixed_tp_price=target if not partial_exit else None,
                    exit_reason=reason, exit_price=fill,
                )
                if ticks_prefer_take is not None:
                    diagnostic['exit_check']['trade_ticks_prefer_take'] = ticks_prefer_take
                if signal_stop is not None:
                    diagnostic['exit_check'].update(signal_stop_signal=signal_hit,
                        signal_stop_offset=signal_stop['offset'], signal_stop_hit=signal_stop_hit)
                if partial_exit:
                    diagnostic['exit_check'].update(take_index=len(partial_fills)+1,
                        take_price=target, break_even_price=break_even_level,
                        break_even_hit=break_even_hit, exit_quantity=exit_quantity if fill is not None else None)
            adverse=l if side==1 else h
            mark_adverse=mark[3] if side==1 else mark[2]
            if reason in ('STOP', 'BREAK_EVEN', 'SIGNAL_STOP'):
                close_trigger = reason == 'SIGNAL_STOP' or (reason == 'STOP' and cfg.get('stop_close'))
                adverse=(min(l,fill) if side==1 else max(h,fill)) if close_trigger else fill
                if not close_trigger:
                    stop_trigger = break_even_level if reason == 'BREAK_EVEN' else stop_level
                    # Mark at the open is known. For an intraminute resting stop the
                    # exact Mark at execution is unavailable; retain the fill proxy.
                    mark_adverse = mark[1] if side*(o-stop_trigger) <= 0 else adverse
            record_adverse(adverse, mark_adverse)
            # Veles' candle-based MPU can include the close of the stop minute.
            record_minute_close(c, short_break_even=full_candle and side == -1 and reason == 'BREAK_EVEN')
            if fill is not None:
                if next_open and reason in ('SIGNAL', 'SIGNAL_STOP'):
                    observe_next_open(close_t, mark[4], market_price, marks[idx+1][1])
                apply_exit(fill, reason, exit_fee_rate, exit_quantity, close_t)
                if (full_candle and reason == 'TP' and position is not None
                        and len(position.get('partial_fills', ())) == 1):
                    armed_level = position.get('break_even_price')
                    if armed_level is not None and side*(adverse_price-armed_level) <= 0:
                        # The stop starts at the take fill and cannot use the earlier candle open.
                        stop_price = (min(fill, armed_level) if side == 1
                                      else max(fill, armed_level)) * (1 - side*slip)
                        if close_t == diagnose_at:
                            diagnostic['exit_check']['break_even_after_take'] = dict(
                                stop_price=armed_level, exit_price=stop_price, quantity=position['q'],
                            )
                        apply_exit(stop_price, 'BREAK_EVEN', taker, position['q'], close_t)
                        reason = 'BREAK_EVEN'
                    elif same_minute_short_tp2 and not signal_stop_hit:
                        # The first take left the remaining order active with no touched stop.
                        second_target = take_target(position['cost'] / position['q'])
                        if l <= second_target:
                            second_quantity = take_quantity(close_t)
                            if second_quantity is not None:
                                apply_exit(second_target, 'TP', maker, second_quantity, close_t)
                closed_this_bar = position is None
                resting_stop = reason == 'STOP' and not stop_close
                market_reentry = not first_offset and ((exit_kind == 'fixed' and reason == 'TP')
                                                      or (side == 1 and resting_stop))
                short_limit_reentry = short_custom_limit_entry and (resting_stop or reason == 'BREAK_EVEN')
                closed_by_resting_exit = closed_this_bar and (market_reentry or short_limit_reentry)

            # Apply close-based market adds after evaluating exits on the old position.
            # A stop armed by this fill can only see prices from the subsequent minute.
            if (mode == 'SIGNAL' and fill is None and not signal_exit_deferred
                    and not filled_limit_entry and close_t in add_events
                    and position['filled'] < active_order_end):
                threshold_price = position['orders'][position['filled']][0]
                if side*(c-threshold_price) <= 0:
                    if market_price is None:
                        defer(close_t, 'signal_add')
                    else:
                        # If both orders reach the same open, match the resting
                        # take before changing the position with a market add.
                        if (next_open and (exit_kind == 'fixed' or partial_exit)
                                and side*(market_price-take_target(avg)) >= 0):
                            opening_add = (close_t, market_price)
                        else:
                            if next_open:
                                valuation_price = market_price
                                valuation_mark = marks[idx+1][1]
                                observe_next_open(close_t, mark[4], valuation_price, valuation_mark)
                            if apply_signal_add(close_t, market_price):
                                record_adverse(valuation_price, valuation_mark)
        cancelled_this_bar = not full_candle and pending is not None and profit_signal
        if cancelled_this_bar:
            cancellation = dict(t=iso(close_t), entry_signal_utc=iso(pending['signal_ms']),
                                reason='signal_take_profit')
            signal_exit_cancellations.append(cancellation)
            pending = None
            if close_t == diagnose_at:
                diagnostic['pending_entry_cancellation'] = cancellation
        if close_t in events:
            entries+=1
            # This exit closed in the processed candle, before the next open.
            entry_after_resting_exit = (full_candle and next_open and market_price is not None
                                        and closed_by_resting_exit)
            if position or pending is not None:
                missed += 1
                if close_t == diagnose_at and pending is not None:
                    diagnostic['entry_outcome'] = 'limit_entry_pending'
            elif ((closed_this_bar or cancelled_this_bar) and not cfg['allow_entry_on_exit_bar']
                  and not entry_after_resting_exit):
                missed+=1;blocked_reentries+=1
            elif market_price is None:
                deferred_entries += 1
                defer(close_t, 'entry')
                if close_t == diagnose_at:
                    diagnostic['entry_outcome'] = 'next_open_outside_window'
            else:
                place_entry(close_t, market_price)
                if position is not None:
                    valuation_price = market_price
                    valuation_mark = marks[idx+1][1] if next_open else mark[4]
                    record_adverse(valuation_price, valuation_mark)
        if close_t == diagnose_at:
            diagnostic['position_after'] = _position_snapshot(position)
            if first_offset:
                diagnostic['pending_entry_after'] = _pending_entry_snapshot(pending)
            if diagnostic['entry_signal'] and diagnostic['entry_outcome'] == 'no_signal':
                if position and position['entry_ms'] == close_t:
                    diagnostic['entry_outcome'] = 'opened'
                else:
                    diagnostic['entry_outcome'] = 'position_open' if position else 'same_bar_reentry_blocked'
        net_open=0.
        if position:
            net_open = marked_pnl(valuation_mark)
        if position and (track_retention or on_trade_value is not None):
            # A trade already closed this minute contributes its actual fill only.
            close_price = valuation_price * (1 - side * slip)
            close_notional = position['q'] * close_price
            close_net = (side * (close_notional - position['cost']) - position['fees']
                         + position['funding'] - close_notional * taker + position.get('partial_net', 0.))
            if track_retention:
                position['peak_net'] = max(position.get('peak_net', close_net), close_net)
            if on_trade_value is not None:
                on_trade_value(close_t, close_net)
        equity=realized+net_open;peak=max(peak,equity);dd=max(dd,peak-equity)
        if on_minute is not None:
            quantity=side*position['q'] if position else 0.
            on_minute(close_t,equity,realized,quantity,valuation_mark)
        if close_t%86400000==0 or idx==last-1:curve.append(dict(utc=iso(close_t),realized=realized,open_net=net_open,total_net=equity,budget=budget))
    result=dict(start=iso(start),end=iso(end),days=(end-start)/86400000,config=cfg,closed=len(trades),open_count=int(position is not None),
                realized_net=realized,open_net=net_open,total_net=realized+net_open,mpu=-mpu,net_floating_mpu=-net_mpu,equity_dd=dd,
                minute_close_mpu_usdt=-minute_close_mpu,
                stop_exits=sum(t['exit_reason'] in ('STOP', 'BREAK_EVEN', 'SIGNAL_STOP') for t in trades),wins=sum(t['net']>0 for t in trades),fees=fees,funding=fund,
                max_notional=max_notional,budget_final=budget,raw_entry_signals=entries,missed=missed,rejected=rejects,
                occupied_pct=occupied/((end-start)/MINUTE)*100,max_losing_streak=max_streak,
                max_hours=max((t['duration_hours'] for t in trades),default=0),
                same_bar_reentries_blocked=blocked_reentries,
                open_position=None if not position else dict(entry_utc=iso(position['entry_ms']),filled=position['filled'],
                                                            average_entry=position['cost']/position['q'],quantity=position['q'],
                                                            net=net_open,days=(end-position['entry_ms'])/86400000,mpu=-position['mpu']))
    if track_reference_mpu:
        result['minute_close_mpu_basis'] = dict(loss_usdt=str(reference_loss),
                                                position_notional_usdt=str(reference_notional))
    result['order_rejections_observed'] = bool(rejects or rejected_adds or rejected_take_levels)
    if mode == 'SIGNAL':
        result['rejected_adds'] = rejected_adds
    if next_open:
        result['next_open_deferrals'] = next_open_deferrals
    if first_offset:
        result.update(pending_entry=_pending_entry_snapshot(pending),
                      signal_exit_cancellations=signal_exit_cancellations,
                      pull_up_cancellations=pull_up_cancellations,
                      ambiguous_limit_entries=ambiguous_entries)
    if exit_kind not in ('fixed', 'partial', 'reference'):
        result.update(blocked_take_profit_signals=blocked_take_profit_signals,
                      stop_exits_after_blocked_take_profit=stop_exits_after_blocked_take_profit)
    if signal_stop is not None:
        result['signal_stop_exits'] = sum(t['exit_reason'] == 'SIGNAL_STOP' for t in trades)
    if partial_exit:
        result.update(partial_tp_fills=partial_take_fills,
                      rejected_take_levels=len(rejected_take_levels),
                      break_even_exits=sum(t['exit_reason'] == 'BREAK_EVEN' for t in trades))
        if position:
            result['open_position'].update(realized_partial_net=position.get('partial_net', 0.),
                exit_fills=position.get('partial_fills', []), break_even_price=position.get('break_even_price'),
                averaging_cancelled=position.get('averaging_cancelled', False))
    if diagnose_at is not None:
        result['diagnostic'] = diagnostic
    open_partial_net = position.get('partial_net', 0.) if position else 0.
    assert abs(sum(t['net'] for t in trades)+open_partial_net-realized)<1e-7
    rejected_entries = len({r['t'] for r in rejects})
    assert (len(trades) + result['open_count'] + missed + rejected_entries
            + pull_up_cancellations + len(signal_exit_cancellations)
            + deferred_entries + int(pending is not None) == entries)
    return result,trades,curve
