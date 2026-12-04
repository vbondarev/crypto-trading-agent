"""Compare Veles exits on frozen static grids and saved entry signals."""

import argparse
import hashlib
import json
from itertools import product
from pathlib import Path
from statistics import median

from .core import simulate
from .data import load_data
from .indicators import MINUTE, iso
from .retention import annotate_reference, describe_exit_validation, read_entry_signals, summarize_trades
from .run import PreparedReplay, write_rows
from .signals import ClosedSeries


def exit_cases(variants, protections):
    exit_fields = {'exit', 'pnl', 'take_profits', 'break_even'}
    for take in variants:
        if set(take['engine']) - exit_fields:
            raise ValueError('A take-profit variant cannot change the frozen grid')
        if (take['engine']['exit'] not in ('fixed', 'partial')) != ('indicator' in take):
            raise ValueError('Signal take-profit requires an indicator and other takes omit it')
    for stop in protections:
        expected = {'id', 'indicator', 'offset'} if 'indicator' in stop else {'id'}
        if set(stop) != expected:
            raise ValueError('Protection can add only an early signal and its offset')
    cases = [(f'{take["id"]}/{stop["id"]}', take, stop)
             for take, stop in product(variants, protections)]
    if not cases or len({case[0] for case in cases}) != len(cases):
        raise ValueError('Provide distinct exit combinations')
    return cases


def compare_window(data, signals, events, engine, cases, window, rules, *, filter_coverage=None):
    if (engine['mode'] not in ('SIMPLE', 'CUSTOM') or engine['reinvest']
            or engine.get('next_open') or engine.get('signal_stop') is not None):
        raise ValueError('The common reference requires a fixed-budget static grid and ordinary stop')
    start, end = window
    signals = {stamp for stamp in signals if start < stamp <= end}
    if not signals:
        raise ValueError('No saved entry signals in the comparison window')
    runs = []
    filter_coverage = filter_coverage or {}
    for case_id, take, stop in cases:
        cfg = dict(engine, **take['engine'])
        stop_group = stop.get('indicator')
        if stop_group is not None:
            cfg['signal_stop'] = {'offset': stop['offset']}
        take_group = take.get('indicator')
        take_events = {} if take_group is None else {cfg['exit']: events[take_group]}
        stop_events = None if stop_group is None else events[stop_group]
        outcome, trades, _ = simulate(data, signals, take_events, cfg, start, end,
                                      track_retention=True, stop_events=stop_events)
        if outcome['raw_entry_signals'] != len(signals):
            raise ValueError('Replay did not account for every saved entry signal')
        coverage = {name: filter_coverage[name] for name in (take_group, stop_group)
                    if name in filter_coverage}
        runs.append((case_id, take['id'], stop['id'], outcome, coverage, trades))

    annotate_reference(data, dict(engine, pnl=0.), [run[-1] for run in runs], end,
                       rules['reference_horizon_days'] * 1440 * MINUTE,
                       rules['strong_reference_peak_usdt'])
    summaries, journals = [], {}
    for case_id, take_id, stop_id, outcome, coverage, trades in runs:
        worst = min((trade['net'] for trade in trades), default=0.)
        retention = summarize_trades(trades)
        strong = summarize_trades([trade for trade in trades if trade['strong_continuation']])
        rejected_takes = outcome.get('rejected_take_levels', 0)
        risk_breaches = []
        if -worst > rules['loss_limit_usdt']:
            risk_breaches.append('closed_loss_limit_exceeded')
        if outcome['net_floating_mpu'] > rules['loss_limit_usdt']:
            risk_breaches.append('adverse_mark_limit_exceeded')
        if outcome['equity_dd'] > rules['drawdown_limit_usdt']:
            risk_breaches.append('drawdown_limit_exceeded')
        if outcome['order_rejections_observed']:
            risk_breaches.append('order_rejected')
        risk_pass = bool(trades) and not risk_breaches
        retention_pass = (
            retention['giveback_mean_usdt'] is not None
            and retention['giveback_mean_usdt'] <= rules['mean_giveback_limit_usdt']
            and strong['missed_evaluable'] >= rules['minimum_strong_observations']
            and strong['missed_median_usdt'] <= rules['strong_median_missed_limit_usdt']
        )
        summaries.append(dict(
            case=case_id, take=take_id, protection=stop_id, engine=outcome['config'],
            raw_signals=len(signals), net_usdt=outcome['total_net'],
            net_per_signal_usdt=outcome['total_net']/len(signals),
            drawdown_usdt=outcome['equity_dd'], max_notional_usdt=outcome['max_notional'],
            worst_trade_usdt=worst, adverse_mark_usdt=outcome['net_floating_mpu'],
            closed=outcome['closed'], open=outcome['open_count'], missed=outcome['missed'],
            pull_up_cancellations=outcome.get('pull_up_cancellations', 0),
            ambiguous_entries=outcome.get('ambiguous_limit_entries', 0),
            rejected_entry_signals=len({r['t'] for r in outcome['rejected']}),
            rejected_take_levels=rejected_takes, partial_fills=outcome.get('partial_tp_fills', 0),
            stops=outcome['stop_exits'], early_stops=outcome.get('signal_stop_exits', 0),
            break_even_exits=outcome.get('break_even_exits', 0),
            fees_usdt=outcome['fees'], funding_usdt=outcome['funding'],
            median_hours=median(t['duration_hours'] for t in trades) if trades else None,
            blocked_take_profit_signals=outcome.get('blocked_take_profit_signals', 0),
            stop_exits_after_blocked_take_profit=outcome.get('stop_exits_after_blocked_take_profit', 0),
            retention=retention, strong_retention=strong, risk_pass=risk_pass,
            risk_breaches=risk_breaches, signal_coverage=coverage,
            signal_coverage_pass=all(item['status'] == 'COMPLETE' for item in coverage.values()),
            retention_pass=retention_pass,
        ))
        journals[case_id] = trades
    return summaries, journals


def choose_on_training(rows):
    eligible = [row for row in rows if row['net_usdt'] > 0 and row['risk_pass'] and row['retention_pass']
                and row.get('signal_coverage_pass', True)]
    return max(eligible, key=lambda row: (row['net_per_signal_usdt'], -row['drawdown_usdt']),
               default=None)


def run(manifest_path, signals_path, plan_path, output):
    manifest_bytes = manifest_path.read_bytes()
    manifest = json.loads(manifest_bytes)
    plan_bytes = plan_path.read_bytes()
    plan = json.loads(plan_bytes)
    pairs = plan['pairs']
    if not pairs or len({pair['id'] for pair in pairs}) != len(pairs):
        raise ValueError('Provide distinct frozen entry/grid pairs')
    manifest['data']['warm'].update(plan.get('warm', {}))
    start, end = (manifest['period'][key] for key in ('start_ms', 'end_ms'))
    split = plan['validation_start_ms']
    if not start < split < end:
        raise ValueError('Validation start must be inside the pilot period')
    windows = {'train': (start, split), 'validation': (split, end), 'year': (start, end)}
    rows, marks, funding, instrument, warm, _ = load_data(manifest, manifest_path.parent)
    interval = int(instrument['fundingInterval']) * MINUTE
    if set(funding) != set(range(-(-start // interval) * interval, end, interval)):
        raise ValueError('Funding timestamps do not match the expected cadence')
    prepared = PreparedReplay(ClosedSeries(rows, warm), marks, funding, instrument)
    filters_by_window = {}
    for label, (first, last) in windows.items():
        events, coverage = {}, {}
        for name, groups in plan['filters'].items():
            coverage[name] = {}
            events[name] = prepared.signal_events(
                groups, first + 1, last + 1, 'union_closes', coverage=coverage[name],
            )
        filters_by_window[label] = events, coverage
    cases = exit_cases(plan['take_profits'], plan['protections'])
    output.mkdir(exist_ok=True, parents=True)
    report_rows, flat_rows, all_trades = [], [], []
    signals_by_entry = {}
    for pair in pairs:
        entry_id = pair['entry_id']
        if entry_id not in signals_by_entry:
            signals_by_entry[entry_id], signal_hash = read_entry_signals(
                signals_path, entry_id, rows, start, end)
        signals = signals_by_entry[entry_id]
        if len(signals) != pair['expected_signals']:
            raise ValueError(f'Saved entry count changed for {pair["id"]}')
        pair_report = dict(id=pair['id'], entry_id=entry_id, windows={},
                           selection_validated=False, validation_status='NOT_CHECKED',
                           validation_reason='no_training_selection',
                           validation_reasons=['no_training_selection'])
        selected_cases = []
        for label, window in windows.items():
            window_cases = cases if label == 'train' else selected_cases
            summaries, journals = [], {}
            if window_cases and any(window[0] < stamp <= window[1] for stamp in signals):
                events, coverage = filters_by_window[label]
                summaries, journals = compare_window(
                    prepared.execution_data, signals, events, pair['engine'], window_cases, window,
                    plan['rules'], filter_coverage=coverage,
                )
            pair_report['windows'][label] = summaries
            if label == 'train':
                chosen = choose_on_training(summaries)
                chosen_id = None if chosen is None else chosen['case']
                pair_report['selected_on_training'] = chosen_id
                selected_cases = [case for case in cases if case[0] == chosen_id]
            elif label == 'validation' and selected_cases:
                if summaries:
                    chosen = summaries[0]
                    status, reasons = describe_exit_validation(
                        chosen['net_usdt'], chosen['risk_pass'], chosen['retention_pass'],
                        chosen['strong_retention']['missed_evaluable'],
                        plan['rules']['minimum_strong_observations'],
                        risk_breaches=chosen['risk_breaches'],
                        signal_coverage_pass=chosen['signal_coverage_pass'],
                    )
                else:
                    status, reasons = 'UNVERIFIED', ['no_entry_signals']
                    case_id, take_id, stop_id, *_ = selected_cases[0]
                    flat_rows.append(dict(
                        pair=pair['id'], window=label, case=case_id, take=take_id, protection=stop_id,
                        raw_signals=0, validation_status=status, validation_reasons=json.dumps(reasons),
                    ))
                pair_report.update(selection_validated=status == 'PASSED', validation_status=status,
                                   validation_reason=reasons[0], validation_reasons=reasons)
            for row in summaries:
                flat_rows.append(dict(pair=pair['id'], window=label, **{
                    key: value for key, value in row.items()
                    if key not in ('engine', 'retention', 'strong_retention', 'risk_breaches', 'signal_coverage')
                }, risk_breaches=json.dumps(row['risk_breaches']),
                    signal_coverage=json.dumps(row['signal_coverage']),
                    validation_status=pair_report['validation_status'] if label == 'validation' else '',
                    validation_reasons=json.dumps(pair_report['validation_reasons']) if label == 'validation' else '',
                    mean_giveback_usdt=row['retention']['giveback_mean_usdt'],
                    strong_median_missed_usdt=row['strong_retention']['missed_median_usdt'],
                    strong_observations=row['strong_retention']['missed_evaluable']))
            for case_id, trades in journals.items():
                for trade in trades:
                    row = dict(pair=pair['id'], window=label, case=case_id, **trade)
                    row['exit_fills'] = json.dumps(trade.get('exit_fills', []), separators=(',', ':'))
                    all_trades.append(row)
            print(f'{pair["id"]} {label}: {len(summaries)} exit combinations', flush=True)
        report_rows.append(pair_report)

    report = dict(
        market=manifest['market'], windows={key: list(map(iso, value)) for key, value in windows.items()},
        plan=plan, combinations_per_pair=len(cases), minutes=(end-start)//MINUTE,
        funding_records=len(funding), manifest_sha256=hashlib.sha256(manifest_bytes).hexdigest(),
        source=manifest['source'], retrieved_utc=manifest['retrieved_utc'],
        signal_sha256=signal_hash, plan_sha256=hashlib.sha256(plan_bytes).hexdigest(),
        code_sha256={file.name: hashlib.sha256(file.read_bytes()).hexdigest()
                     for file in sorted(Path(__file__).parent.glob('*.py'))},
        pairs=report_rows,
    )
    (output/'results.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
    write_rows(output/'matrix.csv', flat_rows)
    write_rows(output/'trades.csv', all_trades)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for option in ('manifest', 'signals', 'plan', 'out'):
        parser.add_argument(f'--{option}', required=True, type=Path)
    args = parser.parse_args()
    run(args.manifest, args.signals, args.plan, args.out)
