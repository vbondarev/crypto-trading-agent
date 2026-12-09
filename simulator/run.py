"""Offline configurable replay. python -m simulator.run --config ... --out ...

Closed-candle research indicators are listed with their local defaults in
simulator.research_indicators.INDICATORS. For example, a SuperTrend argument
is {"name": "SuperTrend", "tf": 15, "method": "closed", "period": 10, "k": 3}.
Lengths are measured in bars, ROC period is the lag, and indicator outputs
stated in percent use percentage points. Veles numerical parity is unverified.

Calendar arguments use the candle's closing timestamp in UTC. Ichimoku Leading
Spans A and B return the visible cloud with its 26-bar displacement. Lagging
Span returns the close from lag_shift bars earlier (default 26), a causal
numeric lag rather than the back-plotted chart line. Volume Spike Detector
uses the current volume divided by the SMA including that bar.

Condition operators also accept "cross_up" and "cross_down". A cross allows
equality immediately before the close and requires a strict move beyond the
other operand at the close. With mixed intervals each operand uses the latest
closed value available before and at the scheduled boundary, honoring its shift.

Optional engine settings for a limit first entry:
- first_order_offset is a fraction (0.01 means 1%). Zero is the market default.
- pull_up is the favorable move as a positive fraction from the signal price
  reference, or null to disable. It applies until the first limit fills.
- Full Candle matches the limit against the candle range, then checks any
  pending limit for pull-up at the close. A close at or beyond the pull-up level
  cancels the pending order.
- In other modes, the open decides if it reaches either threshold.
  limit_entry_priority selects pull_up (default) or fill when both levels are
  touched after the open.
- max_resting_limits counts the first order among initial limit slots.
  After execution, freed slots are replenished for the following minute.

The reference is the signal close or the next open when engine.next_open is set.
With Full Candle and next_open, a market entry signal at the starting boundary
can execute at the first minute's open using a candle that has already closed.
Within the window, a fixed take that fully closed the preceding candle's
position also permits a new market entry at the next open.
The next open must fall inside the replay window. An execution deferred beyond
the cutoff is reported in next_open_deferrals and leaves position and fees intact.
The submitted limit grid starts matching on the following minute. The first
limit fills at its rounded limit price and pays the modeled maker fee. The
remaining offsets still use the first order price as their base.

Optional data.trade_ticks entries use minute_ms, path and sha256. Each file
holds a complete minute of public trades in chronological order as JSON rows
[timestamp_seconds, symbol, price, quantity]. Fractional timestamps, prices
and quantities can be strings to preserve precision. The loader verifies the
market, minute, high, low, close and volume against the trade candle.
In Full Candle LONG, these trades can settle a clash between a fixed take and
an ordinary stop active before the minute. Without a proven order of touches,
the simulator uses its candle-based priority.

SIGNAL orders can use strategy.add_groups for a shared confirmation filter
on all later orders. In per_group mode, set strategy.group_schedules.add
to one schedule per filter group. Other schedules use argument candle closes.
An eligible add fills at the signal close or the following open with next_open.
Exits on the existing position take priority at that boundary. Protection
armed by the add starts checking prices in the following minute. Exchange
rejections at the attempted add price appear in rejected_adds and set
order_rejections_observed even without a diagnostic timestamp. The order
execution assessment rejects the replay when an order was rejected.

The ordinary percentage stop in SIGNAL becomes active after all planned
orders have filled. Its basis is the actual last fill price, including the
modeled slippage at entry. For a single-order grid it uses that first fill.
This SIGNAL behavior also applies to saved configurations that specify
stop_basis="anchor_additive".
The percentage basis was verified in the SOLUSDT Bybit Futures G07 backtest.
For the verified Veles Bybit Futures LONG CUSTOM configuration, set
engine.stop_basis="last_fill_percent" explicitly. Legacy CUSTOM and SIMPLE
configurations retain the additive offset from the first-order anchor.

For a signal take-profit, engine.pnl=null disables the minimum P&L check.
Zero keeps the nonnegative price move check. Fixed take-profit requires a
numeric target. Its price is floored to the instrument tick size. A signal
take in Full Candle applies to an open position only. In other modes a
signal take at the close cancels an unfilled entry after limit and pull-up
matching and skips the P&L threshold while flat. A new entry at that same
boundary follows the simulator's allow_entry_on_exit_bar setting.
With Full Candle, a price-based take can fill on the first limit entry's
candle when its target is touched and no averaging order has filled there.

Partial take-profits use engine.exit="partial" and engine.take_profits with
ordered {"offset": 0.01, "share": 0.5} rows. Shares total 1, and the final
level closes the rounded remainder. Omit strategy.exit_groups for this mode.
The first take follows the first fill. An already active take reached on the
open executes before later extrema, adds and close-based signals, unless an
active resting stop also triggers on the open. With Full Candle, a resting
averaging limit touched during the minute also takes precedence over an active
take reached on the open. A later stop uses the remaining quantity. With
ambiguous OHLC touches the existing stop precedence applies.
After averaging or a take, a new take can fill from the next minute.
Without break-even, a later add is allocated across the remaining takes in
proportion to their remaining shares.

Optional engine.break_even accepts {"basis": "average", "offset": 0} or
"take_profit" as the basis. The first take cancels remaining adds and arms
the stop at the average. In "take_profit" mode a later take moves the stop
to the take preceding the one just filled. The signed deviation is measured
in the favorable direction. This is a price trigger before execution costs.
With execution.veles_calculation set to "Full Candle", the new stop from the
first take can fill on that candle if its adverse extreme reaches the stop.
When the execution setting is absent, comparison_deals.veles_calculation
supplies the mode for existing replay configurations.

Optional engine.signal_stop={"offset": -0.02} uses strategy.stop_groups
and, in per_group mode, strategy.group_schedules.stop. Its offset is based
on the position average after eligible resting grid fills and before
any signal add at the same close. A negative threshold requires a
move at least that far against the position, a positive one a favorable
move at least that far. null disables the threshold inside the object.
The exit is market at the signal close (or the engine's next-open setting).
Resting stops take priority if touched that minute, then the signal stop,
then take-profit. This is the replay policy for ambiguous minute candles.

The closed balance drawdown uses price P&L less exchange fees at each deal
close. For UI comparison, reference.closed_balance_rounding defaults to "auto".
It selects the mode that reproduces the journal Net for all comparable
deals, matched by entry, exit and filled grid count. If both modes agree or
the evidence is inconclusive, it uses "truncate". Set "truncate" or "half_up"
to select the mode explicitly. The report shows matches for both modes.
Equity drawdown separately includes changes in open positions.
Platform header Net subtracts the exchange fees already paid on the open
deal from closed-deal Net. Reference reports can expose the observed header
as platform_results.header_net_usdt; older reports use closed_net_usdt.
The default "auto" for reference.header_net_rounding and reference.mpu_rounding
uses the cent rounding mode confirmed by comparable closed-deal Net in the
Veles journal. Without a unique match, header Net uses "half_up" and MPU uses
"truncate". Either field also accepts an explicit "half_up" or "truncate".
Header Net is rounded after summing closed-deal Net and subtracting open-deal fees.
The minute-close MPU records gross loss at trade candle closes for Veles
comparison. In Full Candle it includes the exit candle's trade close when a
fixed take closes the full position at the open, using the position before
the exit. On a SHORT break-even exit it also considers the loss at that close
on the full position acquired before the partial takes. Veles comparison
rounds the loss fraction to 18 decimal places
before multiplying it by the position notional at the maximum loss.
MPU is compared as a positive USDT amount.

With comparison_deals configured, results.json includes the first observable
Veles divergence and a local replay trace at that minute when available.
Set comparison_deals.veles_calculation to "Full Candle" for a Veles minute
journal in that mode. For limit entries, provide entry_fill_msk in the deal CSV
from the first executed order, using the same format as entry_msk. In Full
Candle, the first limit fill and the closing take-profit (fixed or final
partial) are compared at the candle's closing boundary. The report preserves
the original timestamps and flags limit deals whose first fill time is missing.
When the Veles journal gives STOP, local SIGNAL_STOP and BREAK_EVEN count as
matching exit reasons. The deal report retains both original reasons.
"""
import argparse
import csv
import hashlib
import json
from collections import OrderedDict
from datetime import datetime
from decimal import Decimal, ROUND_DOWN, ROUND_HALF_UP, localcontext
from pathlib import Path
from threading import Lock
from .core import simulate, validate_config
from .data import funding_coverage, load_data, load_trade_ticks
from .signals import ClosedSeries, describe_signal_checks, signal_events, validate_group_schedules
from .compare import (
    CENT, CENT_ROUNDING, closed_balance_metrics, compare_deals, resolve_rounding, select_closed_balance_rounding,
)


MPU_FRACTION_PRECISION = Decimal('1e-18')


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def strategy_schedule(strategy, engine_mode, *, exit_kind=None, signal_stop=False):
    mode = strategy['evaluation_schedule']
    if mode not in ('per_group', 'union_closes', 'legacy_trigger_only'):
        raise ValueError('Unknown evaluation schedule: '+str(mode))
    stages = ('entry',) if exit_kind == 'partial' else ('entry', 'exit')
    if exit_kind == 'partial' and strategy.get('exit_groups'):
        raise ValueError('Partial take-profits do not use exit_groups')
    if 'add_groups' in strategy:
        if engine_mode != 'SIGNAL':
            raise ValueError('add_groups requires SIGNAL order mode')
        groups = strategy['add_groups']
        if not isinstance(groups, list) or not groups or any(
            not isinstance(group, list) or not group for group in groups
        ):
            raise ValueError('add_groups requires non-empty filter groups')
        stages += ('add',)
    if signal_stop != ('stop_groups' in strategy):
        raise ValueError('Signal stop engine settings and strategy.stop_groups must be supplied together')
    if signal_stop:
        groups = strategy['stop_groups']
        if not isinstance(groups, list) or not groups or any(
            not isinstance(group, list) or not group for group in groups
        ):
            raise ValueError('stop_groups requires non-empty filter groups')
        stages += ('stop',)
    if mode == 'per_group':
        schedules = strategy.get('group_schedules')
        if not isinstance(schedules, dict) or set(schedules) != set(stages):
            raise ValueError('per_group requires group schedules for '+', '.join(stages))
        for stage in stages:
            validate_group_schedules(strategy[stage+'_groups'], schedules[stage])
        return schedules
    if 'group_schedules' in strategy:
        raise ValueError('Group schedules require per_group mode')
    return {}


def read_config(path):
    config = json.loads(path.read_text(encoding='utf-8'))
    if config['schema_version'] != 1:
        raise ValueError('Unsupported configuration version')
    validate_config(dict(config['engine'],allow_entry_on_exit_bar=config['execution']['allow_entry_on_exit_bar']))
    if not 0 <= config['engine']['reinvest'] <= 1:
        raise ValueError('Reinvestment must be a fraction between 0 and 1')
    engine = config['engine']
    strategy_schedule(config['strategy'], engine['mode'], exit_kind=engine['exit'],
                      signal_stop=engine.get('signal_stop') is not None)
    return config


class PreparedReplay:
    """Share candles, indicators and recent signals for one read-only dataset."""

    _SIGNAL_CACHE_SIZE = 8

    def __init__(self, source, marks, funding, instrument, *, trade_ticks=None):
        self.source = source
        self.execution_data = ([row[:5] for row in source.rows], marks, funding, instrument)
        self.trade_ticks = trade_ticks
        self._signal_cache = OrderedDict()
        self._signal_cache_lock = Lock()

    def signal_events(self, groups, start, end, schedule, *, legacy_tf=None, group_schedules=None,
                      coverage=None):
        key = json.dumps((groups, start, end, schedule, legacy_tf, group_schedules),
                         sort_keys=True, separators=(',', ':'))
        with self._signal_cache_lock:
            cached = self._signal_cache.get(key)
            if cached is not None:
                self._signal_cache.move_to_end(key)
        if cached is None:
            observed = {}
            events = frozenset(signal_events(groups, self.source, start, end, schedule,
                                            legacy_tf=legacy_tf, group_schedules=group_schedules,
                                            coverage=observed))
            with self._signal_cache_lock:
                cached = self._signal_cache.setdefault(key, (events, observed))
                self._signal_cache.move_to_end(key)
                if len(self._signal_cache) > self._SIGNAL_CACHE_SIZE:
                    self._signal_cache.popitem(last=False)
        events, observed = cached
        if coverage is not None:
            coverage.update(status=observed['status'],
                            groups=[dict(group) for group in observed['groups']])
        return events


def replay(config, rows, marks, funding, instrument, warm, schedule=None, *, on_minute=None, trade_ticks=None):
    prepared = PreparedReplay(ClosedSeries(rows, warm), marks, funding, instrument, trade_ticks=trade_ticks)
    return replay_prepared(config, prepared, schedule, on_minute=on_minute)


def replay_prepared(config, prepared, schedule=None, *, on_minute=None, diagnose_at=None):
    start, end = config['period']['start_ms'], config['period']['end_ms']
    if diagnose_at is not None and not start < diagnose_at <= end:
        raise ValueError('Diagnostic minute is outside the replay period')
    strategy, engine = config['strategy'], config['engine']
    execution = config['execution']
    calculation = execution.get('veles_calculation', config.get('comparison_deals', {}).get('veles_calculation'))
    full_candle = calculation == 'Full Candle'
    schedules = strategy_schedule(strategy, engine['mode'], exit_kind=engine['exit'],
                                  signal_stop=engine.get('signal_stop') is not None)
    entry_mode = schedule or strategy['evaluation_schedule']
    legacy_tf = execution.get('legacy_trigger_tf') if entry_mode=='legacy_trigger_only' else None
    # Event schedules use an exclusive millisecond bound. Preserve the final
    # close for next-open deferrals even though its execution is outside the window.
    schedule_end = end + 1 if engine.get('next_open') else end
    # The opening boundary precedes the first evaluated minute close.
    schedule_start = start + 1
    entry_start = (start if full_candle and engine.get('next_open') and not engine.get('first_order_offset')
                   else schedule_start)
    signal_coverage = {'entry': {}}
    entry = prepared.signal_events(strategy['entry_groups'], entry_start, schedule_end, entry_mode,
        legacy_tf=legacy_tf,
        group_schedules=schedules.get('entry') if entry_mode=='per_group' else None,
        coverage=signal_coverage['entry'])
    action_schedule = 'per_group' if schedules else 'union_closes'
    action_stages = [] if engine['exit'] == 'partial' else ['exit']
    action_stages.extend(stage for stage in ('add', 'stop') if stage+'_groups' in strategy)
    action_events = {}
    for stage in action_stages:
        signal_coverage[stage] = {}
        action_events[stage] = prepared.signal_events(
            strategy[stage+'_groups'], schedule_start, schedule_end, action_schedule,
            group_schedules=schedules.get(stage), coverage=signal_coverage[stage],
        )
    options = dict(engine,allow_entry_on_exit_bar=True if schedule=='legacy_trigger_only' else execution['allow_entry_on_exit_bar'])
    result, trades, curve = simulate(prepared.execution_data, entry,
        {engine['exit']:action_events.get('exit', set())}, options, start, end,
        on_minute=on_minute, add_events=action_events.get('add'), diagnose_at=diagnose_at,
        stop_events=action_events.get('stop'), full_candle=full_candle,
        track_reference_mpu='reference' in config, trade_ticks=prepared.trade_ticks)
    result['signal_coverage'] = signal_coverage
    _, _, funding, instrument = prepared.execution_data
    result['funding_coverage'] = funding_coverage(funding, instrument, start, end)
    diagnostic = result.get('diagnostic')
    if diagnostic is not None:
        clocks = {'entry': entry_mode, **dict.fromkeys(action_stages, action_schedule)}
        diagnostic['signal_checks'] = {
            stage: describe_signal_checks(
                strategy[stage+'_groups'], prepared.source,
                entry_start if stage == 'entry' else schedule_start, schedule_end, diagnose_at, mode,
                legacy_tf=legacy_tf if stage == 'entry' else None,
                group_schedules=schedules.get(stage) if mode == 'per_group' else None,
            )
            for stage, mode in clocks.items()
        }
    rejection_reasons = [
        reason for field, reason in (
            ('rejected', 'entry_grid_order_rejected'),
            ('rejected_adds', 'signal_add_order_rejected'),
            ('rejected_take_levels', 'partial_take_order_rejected'),
        ) if result.get(field)
    ]
    if rejection_reasons:
        result['order_execution_assessment'] = dict(status='REJECTED', reasons=rejection_reasons)
    closed_net = sum(t['net']-t['funding'] for t in trades)
    open_deal_fees = 0.0
    if result['open_position'] is not None:
        # The fee ledger includes partial exits still attached to the open deal.
        open_deal_fees = result['fees'] - sum(t['fees'] for t in trades)
    positive = sum(max(0,t['net']-t['funding']) for t in trades)
    negative = -sum(min(0,t['net']-t['funding']) for t in trades)
    model, billed = config['service_fee_model'], {}
    for t in trades:
        month = t['exit_utc'][:7]
        fee = min(max(0,model['monthly_cap_usdt']-billed.get(month,0)),
                  model['positive_gross_share']*max(0,t['price_pnl']))
        billed[month] = billed.get(month,0)+fee
    balance_rounding = config.get('reference', {}).get('closed_balance_rounding', 'auto')
    # Automatic selection needs the paired journal, which run() reads after replay.
    replay_rounding = 'truncate' if balance_rounding == 'auto' else balance_rounding
    result.update(platform_closed_net=closed_net, open_deal_fees_usdt=open_deal_fees,
        platform_header_net=closed_net-open_deal_fees, service_fee=sum(billed.values()),
        economic_net=result['total_net']-sum(billed.values()),
        profit_factor=positive/negative if negative else None,
        schedule=entry_mode, **closed_balance_metrics(trades, rounding=replay_rounding))
    return result, trades, curve, set(entry)


def write_rows(path, rows):
    with path.open('w', newline='', encoding='utf-8') as handle:
        if rows:
            writer = csv.DictWriter(handle, fieldnames=list(rows[0]))
            writer.writeheader()
            writer.writerows(rows)


def run(config_path, out):
    config_path, out = config_path.resolve(), out.resolve()
    config = read_config(config_path)
    reference_spec = config.get('reference', {})
    rounding_requests = {}
    for setting in ('header_net_rounding', 'mpu_rounding', 'closed_balance_rounding'):
        requested = reference_spec.get(setting, 'auto')
        if not isinstance(requested, str) or (requested != 'auto' and requested not in CENT_ROUNDING):
            raise ValueError(f'reference.{setting} must be auto, half_up or truncate')
        rounding_requests[setting] = requested
    balance_rounding = rounding_requests['closed_balance_rounding']
    rows, marks, funding, instrument, warm, evidence = load_data(config,config_path.parent)
    trade_ticks = load_trade_ticks(config, config_path.parent, rows, evidence)
    print('INPUT VERIFIED:',config['market']['symbol'],len(rows),'minute bars',flush=True)
    out.mkdir(exist_ok=True,parents=True)
    results = []
    trade_ledgers = []
    modes = [('configured',None)]
    if (config['strategy']['evaluation_schedule']=='union_closes'
            and 'reference' in config and 'legacy_trigger_tf' in config['execution']):
        modes = [('legacy-control','legacy_trigger_only'),('synchronized','union_closes')]
    prepared = PreparedReplay(ClosedSeries(rows, warm), marks, funding, instrument, trade_ticks=trade_ticks)
    for name, schedule in modes:
        result, trades, curve, signals = replay_prepared(config, prepared, schedule)
        write_rows(out/(name+'-trades.csv'),trades)
        write_rows(out/(name+'-equity.csv'),curve)
        (out/(name+'-signals.json')).write_text(json.dumps(sorted(signals)),encoding='utf-8')
        result['name'] = name
        results.append(result)
        trade_ledgers.append(trades)
        print(name, 'Net',result['platform_closed_net'],'stops',result['stop_exits'],
              'closed',result['closed'],'open',result['open_count'],flush=True)
    deals = None
    if 'comparison_deals' in config:
        deal_spec = config['comparison_deals']
        deal_path = (config_path.parent/deal_spec['path']).resolve()
        if digest(deal_path) != deal_spec['sha256']:
            raise ValueError('Platform deal evidence hash mismatch')
        evidence[str(deal_path)] = deal_spec['sha256']
        calculation = deal_spec.get('veles_calculation', config['execution'].get('veles_calculation'))
        deals = compare_deals(deal_path, trade_ledgers[-1], local_open=results[-1]['open_position'],
                              veles_calculation=calculation, exit_kind=config['engine']['exit'],
                              limit_entry=bool(config['engine'].get('first_order_offset')),
                              closed_balance_rounding=balance_rounding)
        journal_selection = deals.pop('journal_net_rounding_selection')
        rounding_selection = deals.pop('closed_balance_rounding_selection')
        if balance_rounding == 'auto' and rounding_selection['selected'] == 'half_up':
            for result, ledger in zip(results[:-1], trade_ledgers[:-1]):
                result.update(closed_balance_metrics(ledger, rounding=rounding_selection['selected']))
            results[-1].update(deals['local_closed_balance'])
    else:
        journal_selection = select_closed_balance_rounding('auto')
        rounding_selection = resolve_rounding(balance_rounding, journal_selection, fallback='truncate')
    comparison = None
    if 'reference' in config:
        reference_path = (config_path.parent/reference_spec['path']).resolve()
        if digest(reference_path) != reference_spec['sha256']:
            raise ValueError('Platform evidence hash mismatch')
        evidence[str(reference_path)] = reference_spec['sha256']
        reference = json.loads(reference_path.read_text(encoding='utf-8'))
        actual = reference['platform_results']
        corrected = results[-1]
        veles_header_net = (actual['header_net_usdt'] if 'header_net_usdt' in actual
                            else actual['closed_net_usdt'])
        header_selection = resolve_rounding(rounding_requests['header_net_rounding'], journal_selection,
                                            fallback='half_up')
        header_rounding = header_selection['selected']
        local_header_net = Decimal(str(corrected['platform_header_net']))
        if header_rounding == 'truncate':
            # Strip binary noise before truncating values at exact cent boundaries.
            local_header_net = round(local_header_net, 12)
        local_header_net = local_header_net.quantize(CENT, rounding=CENT_ROUNDING[header_rounding])
        comparison = dict(reference_url=reference['url'],platform=actual,
            local=[{k:r[k] for k in ('name','platform_closed_net','platform_header_net',
                                    'open_deal_fees_usdt','mpu','minute_close_mpu_usdt','equity_dd',
                                    'closed_balance_drawdown_usdt','closed_balance_drawdown_ui_usdt',
                                    'closed','stop_exits','open_count','economic_net')} for r in results],
            header_net=dict(local_usdt=float(local_header_net), veles_usdt=veles_header_net,
                            delta_usdt=float(local_header_net-Decimal(str(veles_header_net)))),
            header_net_rounding=header_rounding,
            header_net_rounding_selection=header_selection,
            closed_delta=corrected['closed']-actual['closed_trades'],
            stop_delta=corrected['stop_exits']-actual['stop_exits'],
            platform_parity_proven=False)
        if 'closed_net_usdt' in actual:
            comparison['net_delta'] = corrected['platform_closed_net']-actual['closed_net_usdt']
        if actual.get('mpu_usdt') is not None:
            mpu_selection = resolve_rounding(rounding_requests['mpu_rounding'], journal_selection, fallback='truncate')
            mpu_rounding = mpu_selection['selected']
            veles_mpu = abs(Decimal(str(actual['mpu_usdt'])))
            basis = corrected['minute_close_mpu_basis']
            loss, notional = Decimal(basis['loss_usdt']), Decimal(basis['position_notional_usdt'])
            with localcontext() as context:
                context.prec = 50
                fraction = (loss / notional if notional else Decimal(0)).quantize(
                    MPU_FRACTION_PRECISION, rounding=ROUND_HALF_UP,
                )
                local_mpu = (fraction * notional).quantize(CENT, rounding=CENT_ROUNDING[mpu_rounding])
            comparison['mpu_rounding'] = mpu_rounding
            comparison['mpu_rounding_selection'] = mpu_selection
            comparison['minute_close_mpu'] = dict(
                local_usdt=float(local_mpu), veles_usdt=float(veles_mpu),
                delta_usdt=float(local_mpu-veles_mpu),
            )
    if deals is not None:
        if comparison is None:
            comparison = {}
        comparison['deals'] = deals
        difference = deals['first_difference']
        if difference is not None:
            timestamp = int(datetime.fromisoformat(difference['at_utc']).timestamp() * 1000)
            start, end = config['period']['start_ms'], config['period']['end_ms']
            difference['local_trace'] = None
            if start < timestamp <= end:
                replay_result, _, _, _ = replay_prepared(config, prepared, schedule, diagnose_at=timestamp)
                difference['local_trace'] = replay_result['diagnostic']
                difference['local_trace_status'] = 'captured' if difference['local_trace'] else 'no_minute'
            else:
                difference['local_trace_status'] = 'outside_local_period'
    if comparison is not None:
        comparison['closed_balance_rounding'] = rounding_selection['selected']
        comparison['closed_balance_rounding_selection'] = rounding_selection
    artifact = dict(status='DRAFT / NO_TRADE_READY',config=config,config_sha256=digest(config_path),
        source_sha256={p.name:digest(p) for p in Path(__file__).parent.glob('*.py')},
        inputs_sha256=evidence,results=results,comparison=comparison,
        limitations=[('Trade ticks resolve eligible Full Candle LONG take/stop clashes only, without queue or latency'
                      if trade_ticks else 'One-minute OHLC has no intrabar tick path, queue, partial fills or latency'),
                     'No account portfolio or Cross liquidation model',
                     ('Limit entry and pull-up use the signal price reference and OHLC execution order assumptions'
                      if config['engine'].get('first_order_offset') else
                      'Grid pull-up does not apply while holding a position; market first order has zero initial offset'),
                     'Closed-state synchronization is implemented; exact Veles numerical and execution parity is a separate validation'])
    (out/'results.json').write_text(json.dumps(artifact,indent=2),encoding='utf-8')
    return artifact


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--config',type=Path,required=True)
    parser.add_argument('--out',type=Path,required=True)
    args = parser.parse_args()
    run(args.config,args.out)
