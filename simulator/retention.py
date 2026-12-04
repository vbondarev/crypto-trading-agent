"""Compare fixed take-profits with timestamped entries and a shared no-TP reference."""

import argparse
import csv
import hashlib
import io
import json
import math
from bisect import bisect_left
from collections import defaultdict
from pathlib import Path
from statistics import mean, median

from .core import simulate, validate_config
from .data import load_data
from .fetch_bybit import utc_ms
from .indicators import MINUTE
from .run import PreparedReplay, write_rows
from .signals import ClosedSeries


def read_entry_signals(path, entry_id, rows, start, end):
    payload = path.read_bytes()
    closes = {row[0] + MINUTE: row[4] for row in rows}
    signals = set()
    for row in csv.DictReader(io.StringIO(payload.decode('utf-8-sig'))):
        if row['entry_id'] != entry_id:
            continue
        timestamp = int(row['signal_close_ms'])
        if not start < timestamp <= end or timestamp in signals:
            raise ValueError(f'Duplicate or out-of-period signal for {entry_id}: {timestamp}')
        if closes.get(timestamp) != float(row['signal_close_usdt']):
            raise ValueError(f'Signal reference close differs from market data: {timestamp}')
        signals.add(timestamp)
    if not signals:
        raise ValueError(f'No saved signals for {entry_id}')
    return signals, hashlib.sha256(payload).hexdigest()


def reference_values(data, timestamps, config, trade, end, horizon):
    signal = trade['signal_ms']
    deadline = utc_ms(trade['entry_utc']) + horizon
    begin, limit = signal - MINUTE, min(end, deadline)
    first, last = bisect_left(timestamps, begin), bisect_left(timestamps, limit)
    rows, marks, funding, instrument = data
    values = {}
    result, _, _ = simulate(
        (rows[first:last], marks[first:last], funding, instrument),
        {signal}, {'reference': set()}, dict(config, exit='reference'), begin, limit,
        on_trade_value=values.__setitem__,
    )
    complete = deadline <= end or result['stop_exits'] > 0
    return values, complete


def measure_reference(trade, values, complete, strong_threshold):
    exit_ms = trade['exit_ms']
    at_exit = values.get(exit_ms)
    peak = max(values.values(), default=None)
    observed = None
    if at_exit is not None:
        after_exit = max((value for t, value in values.items() if t > exit_ms), default=at_exit)
        observed = max(0., after_exit - at_exit)
    return dict(
        reference_status=('exit_outside_reference' if at_exit is None
                          else 'complete' if complete else 'cutoff_censored'),
        reference_peak_usdt=peak,
        reference_pnl_at_exit_usdt=at_exit,
        missed_continuation_observed_usdt=observed,
        missed_continuation_usdt=observed if complete else None,
        strong_continuation=peak >= strong_threshold if complete and peak is not None else None,
    )


def summarize_trades(trades):
    giveback = [trade['peak_giveback_usdt'] for trade in trades]
    missed = [trade['missed_continuation_usdt'] for trade in trades
              if trade['missed_continuation_usdt'] is not None]
    return dict(trades=len(trades), giveback_median_usdt=median(giveback) if giveback else None,
                giveback_mean_usdt=mean(giveback) if giveback else None,
                giveback_total_usdt=sum(giveback), missed_evaluable=len(missed),
                missed_median_usdt=median(missed) if missed else None,
                missed_total_usdt=sum(missed),
                exits_with_missed_move=sum(value > 0 for value in missed))


def describe_exit_validation(net, risk_pass, retention_pass, strong_observations, minimum_strong,
                             *, risk_breaches=(), signal_coverage_pass=True):
    gaps = []
    if not signal_coverage_pass:
        gaps.append('incomplete_exit_filter_coverage')
    if strong_observations < minimum_strong:
        gaps.append('insufficient_strong_continuations')
    if risk_breaches:
        return 'REJECTED', ['risk_limits_failed', *risk_breaches, *gaps]
    if gaps:
        return 'UNVERIFIED', gaps
    if not risk_pass:
        return 'REJECTED', ['risk_limits_failed']
    if net <= 0:
        return 'REJECTED', ['nonpositive_net']
    if not retention_pass:
        return 'REJECTED', ['profit_retention_failed']
    return 'PASSED', ['profit_risk_and_retention_passed']


def validate_exit_result(net, risk_pass, retention_pass, strong_observations, minimum_strong):
    # Keep the two-field contract for callers without measured breach details.
    status, reasons = describe_exit_validation(
        net, risk_pass, retention_pass, strong_observations, minimum_strong,
    )
    return status, reasons[0]


def annotate_reference(data, config, trade_groups, end, horizon, threshold):
    """Compare every exit from the same entry with one ordinary-stop path."""
    timestamps = [row[0] for row in data[0]]
    trades_by_signal = defaultdict(list)
    for trades in trade_groups:
        for trade in trades:
            trades_by_signal[trade['signal_ms']].append(trade)
    for signal_trades in trades_by_signal.values():
        values, complete = reference_values(data, timestamps, config, signal_trades[0], end, horizon)
        for trade in signal_trades:
            trade.update(measure_reference(trade, values, complete, threshold))
    return trades_by_signal


def compare(data, signals, start, end, plan, output):
    base = plan['engine']
    if base['mode'] not in ('SIMPLE', 'CUSTOM') or base['reinvest'] or base.get('next_open'):
        raise ValueError('Fixed-budget static grids with signal-close entry pricing are required')
    horizon_minutes = plan['reference_horizon_minutes']
    threshold = plan['strong_continuation_usdt']
    if (type(horizon_minutes) is not int or horizon_minutes <= 0
            or not math.isfinite(threshold) or threshold <= 0):
        raise ValueError('Reference horizon and strong-continuation threshold must be positive')
    horizon = horizon_minutes * MINUTE
    targets = plan['targets']
    if len(targets) != 2 or not 0 < targets[0] < targets[1]:
        raise ValueError('Provide exactly two increasing take-profit fractions')
    replays = []
    for name, target in zip(('near', 'far'), targets):
        config = dict(base, exit='fixed', pnl=target)
        validate_config(config)
        result, trades, curve = simulate(data, signals, {}, config, start, end,
                                         track_retention=True)
        replays.append((name, result, trades, curve))
    reference_config = dict(base, pnl=0.)
    trades_by_signal = annotate_reference(data, reference_config, [item[2] for item in replays],
                                          end, horizon, threshold)

    results = []
    for name, result, trades, curve in replays:
        write_rows(output / f'{name}-trades.csv', trades)
        write_rows(output / f'{name}-equity.csv', curve)
        result.update(
            name=name,
            net_usdt_per_original_signal=result['total_net'] / len(signals),
            median_hours=median(trade['duration_hours'] for trade in trades) if trades else None,
            retention=summarize_trades(trades),
            retention_strong=summarize_trades([trade for trade in trades if trade['strong_continuation']]),
            outside_reference=sum(trade['reference_status'] == 'exit_outside_reference' for trade in trades),
            cutoff_censored=sum(trade['reference_status'] == 'cutoff_censored' for trade in trades),
        )
        results.append(result)
    paired = [trades for trades in trades_by_signal.values() if len(trades) == 2]
    paired_strong = [trades for trades in paired if all(
        trade['strong_continuation'] and trade['missed_continuation_usdt'] is not None
        for trade in trades
    )]
    paired_retention = {
        label: {side: summarize_trades([trades[index] for trades in pairs])
                for index, side in enumerate(('near', 'far'))}
        for label, pairs in (('common_closed_signals', paired), ('common_strong_signals', paired_strong))
    }
    return results, paired_retention


def run(manifest_path, signal_path, plan_path, output):
    manifest = json.loads(manifest_path.read_bytes())
    plan = json.loads(plan_path.read_bytes())
    start, end = (manifest['period'][key] for key in ('start_ms', 'end_ms'))
    rows, marks, funding, instrument, warm, _ = load_data(manifest, manifest_path.parent)
    signals, signal_hash = read_entry_signals(signal_path, plan['entry_id'], rows, start, end)
    if len(signals) != plan['expected_signals']:
        raise ValueError(f'Expected {plan["expected_signals"]} saved signals, got {len(signals)}')
    funding_period = int(instrument['fundingInterval']) * MINUTE
    first_funding = -(-start // funding_period) * funding_period
    if set(funding) != set(range(first_funding, end, funding_period)):
        raise ValueError('Funding timestamps do not match the instrument cadence over the year')
    output.mkdir(exist_ok=True, parents=True)
    prepared = PreparedReplay(ClosedSeries(rows, warm), marks, funding, instrument)
    results, paired_retention = compare(prepared.execution_data, signals, start, end, plan, output)
    simulator_path = Path(__file__).parent
    report = dict(
        market=manifest['market'], period=manifest['period'], plan=plan,
        source=manifest['source'], retrieved_utc=manifest['retrieved_utc'],
        manifest_sha256=hashlib.sha256(manifest_path.read_bytes()).hexdigest(),
        signal_sha256=signal_hash, signal_count=len(signals),
        trade_minutes=len(rows), mark_minutes=len(marks), funding_records=len(funding),
        code_sha256={path.name: hashlib.sha256(path.read_bytes()).hexdigest()
                     for path in sorted(simulator_path.glob('*.py'))},
        results=results, paired_retention=paired_retention,
    )
    (output / 'results.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
    print(f'{len(signals)} signals, {len(rows)} synchronized Trade/Mark minutes, {len(funding)} funding records')
    for result in results:
        print(f'{result["name"]}: net {result["total_net"]:.4f} USDT; closed {result["closed"]}; '
              f'drawdown {result["equity_dd"]:.4f} USDT')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for option in ('manifest', 'signals', 'plan', 'out'):
        parser.add_argument(f'--{option}', required=True, type=Path)
    args = parser.parse_args()
    run(args.manifest, args.signals, args.plan, args.out)
