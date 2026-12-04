"""Verify execution-based profit retention and common-reference coverage."""

import csv
import json
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from simulator.indicators import MINUTE
from simulator.exit_matrix import choose_on_training, compare_window, exit_cases, run
from simulator.retention import compare, describe_exit_validation, measure_reference, read_entry_signals, validate_exit_result


class RetentionTests(unittest.TestCase):
    def test_incomplete_filter_coverage_is_the_primary_validation_reason(self):
        self.assertEqual(
            describe_exit_validation(5, True, True, 3, 2, signal_coverage_pass=False),
            ('UNVERIFIED', ['incomplete_exit_filter_coverage']),
        )
        self.assertEqual(
            describe_exit_validation(5, False, True, 3, 2, risk_breaches=['order_rejected'],
                                     signal_coverage_pass=False),
            ('REJECTED', ['risk_limits_failed', 'order_rejected', 'incomplete_exit_filter_coverage']),
        )

    def test_training_selection_excludes_incomplete_exit_signal_coverage(self):
        incomplete = dict(case='signal', net_usdt=10, risk_pass=True, retention_pass=True,
                          signal_coverage_pass=False, net_per_signal_usdt=2, drawdown_usdt=1)
        covered = dict(incomplete, case='fixed', signal_coverage_pass=True, net_per_signal_usdt=1)
        self.assertEqual(choose_on_training([incomplete, covered]), covered)
        self.assertIsNone(choose_on_training([incomplete]))

    def test_exit_matrix_runs_takes_and_independent_stops_on_one_reference(self):
        prices = [100, 102, 104, 97]
        rows = [[index * MINUTE, price, price, price, price]
                for index, price in enumerate(prices)]
        instrument = {'priceFilter': {'tickSize': '.01'},
                      'lotSizeFilter': {'qtyStep': '.01', 'minOrderQty': '.01'}}
        engine = dict(deposit_usdt=100, leverage=1, maker_fee=0, taker_fee=0, offsets=[0],
                      weights=[1], mode='SIMPLE', side=1, stop=.05, slippage=0, reinvest=0,
                      allow_entry_on_exit_bar=False, exit='fixed', pnl=.01)
        takes = [dict(id='fixed-1', engine={'exit': 'fixed', 'pnl': .01}),
                 dict(id='fixed-2', engine={'exit': 'fixed', 'pnl': .02})]
        for share in (.5, .35):
            takes.append(dict(id=f'own-{share}', engine={'exit': 'partial', 'take_profits': [
                {'offset': .01, 'share': share}, {'offset': .06, 'share': 1-share},
            ]}))
        for name in ('ema', 'macd'):
            takes.append(dict(id=name, engine={'exit': 'indicator', 'pnl': None}, indicator=name))
        protections = [dict(id='regular'), dict(id='early', indicator='stop', offset=-.02)]
        events = {'ema': {4*MINUTE}, 'macd': {3*MINUTE}, 'stop': {4*MINUTE}}
        rules = dict(reference_horizon_days=7, strong_reference_peak_usdt=3,
                     loss_limit_usdt=5, drawdown_limit_usdt=35, mean_giveback_limit_usdt=1.5,
                     minimum_strong_observations=1, strong_median_missed_limit_usdt=6)

        summaries, journals = compare_window(
            (rows, rows, {}, instrument), {MINUTE}, events, engine,
            exit_cases(takes, protections), (0, 4*MINUTE), rules,
        )
        self.assertEqual(len(summaries), 12)
        self.assertEqual({trade['reference_peak_usdt'] for trades in journals.values()
                          for trade in trades}, {4})
        own, = journals['own-0.5/early']
        self.assertEqual([leg['reason'] for leg in own['exit_fills']], ['TP', 'SIGNAL_STOP'])
        self.assertEqual(journals['ema/regular'][0]['net'], -3)
        self.assertEqual(journals['ema/early'][0]['exit_reason'], 'SIGNAL_STOP')
        with self.assertRaisesRegex(ValueError, 'cannot change the frozen grid'):
            exit_cases([dict(takes[0], engine=dict(takes[0]['engine'], leverage=2))], protections)

    def test_two_targets_share_reference_and_keep_exit_minute_order(self):
        prices = [100, 102, 104, 103, 99, 98]
        rows = [[index * MINUTE, price, price, price, price]
                for index, price in enumerate(prices)]
        instrument = {
            'priceFilter': {'tickSize': '.01'},
            'lotSizeFilter': {'qtyStep': '.01', 'minOrderQty': '.01'},
        }
        engine = dict(deposit_usdt=100, leverage=1, maker_fee=0, taker_fee=0, offsets=[0],
                      weights=[1], mode='SIMPLE', side=1, stop=.02, slippage=0, reinvest=0,
                      allow_entry_on_exit_bar=False)
        plan = dict(engine=engine, targets=[.01, .05], reference_horizon_minutes=5,
                    strong_continuation_usdt=3)
        with tempfile.TemporaryDirectory() as directory:
            output = Path(directory)
            (near, far), paired = compare((rows, rows, {}, instrument), {MINUTE}, 0,
                                          len(rows) * MINUTE, plan, output)
            with (output / 'near-trades.csv').open(newline='', encoding='utf-8') as handle:
                near_trade = next(csv.DictReader(handle))

        self.assertEqual(near['total_net'], 1)
        # The candle close of 102 occurs after the limit fill at 101.
        self.assertEqual(float(near_trade['peak_net_usdt']), 1)
        self.assertEqual(near['retention']['giveback_total_usdt'], 0)
        self.assertEqual(near['retention']['missed_total_usdt'], 2)
        self.assertEqual(near['retention_strong']['trades'], 1)
        self.assertEqual(far['total_net'], -2)
        self.assertEqual(far['retention']['giveback_total_usdt'], 6)
        self.assertEqual(far['retention']['missed_total_usdt'], 0)
        self.assertEqual(far['retention_strong']['trades'], 1)
        self.assertEqual(paired['common_strong_signals']['near']['trades'], 1)
        self.assertEqual(paired['common_strong_signals']['far']['trades'], 1)

    def test_cutoff_observations_do_not_count_as_complete(self):
        trade = dict(exit_ms=2 * MINUTE)
        values = {MINUTE: 0., 2 * MINUTE: 1., 3 * MINUTE: 4.}
        metrics = measure_reference(trade, values, False, 3.)
        self.assertEqual(metrics['reference_status'], 'cutoff_censored')
        self.assertEqual(metrics['missed_continuation_observed_usdt'], 3.)
        self.assertIsNone(metrics['missed_continuation_usdt'])
        self.assertIsNone(metrics['strong_continuation'])

        trade['exit_ms'] = 4 * MINUTE
        metrics = measure_reference(trade, values, True, 3.)
        self.assertEqual(metrics['reference_status'], 'exit_outside_reference')
        self.assertIsNone(metrics['missed_continuation_usdt'])
        self.assertTrue(metrics['strong_continuation'])

    def test_validation_reports_insufficient_evidence_separately_from_failed_retention(self):
        self.assertEqual(validate_exit_result(1, True, False, 2, 3),
                         ('UNVERIFIED', 'insufficient_strong_continuations'))
        self.assertEqual(validate_exit_result(1, True, False, 3, 3),
                         ('REJECTED', 'profit_retention_failed'))
        self.assertEqual(validate_exit_result(1, True, True, 3, 3),
                         ('PASSED', 'profit_risk_and_retention_passed'))

    def test_exit_matrix_validates_only_the_training_choice(self):
        prices = [100, 102, 104, 95, 100, 100, 101, 102, 100, 100]
        rows = [[(index + 1)*MINUTE, price, price, price, price, 1, price]
                for index, price in enumerate(prices)]
        instrument = {'priceFilter': {'tickSize': '.01'}, 'fundingInterval': 480,
                      'lotSizeFilter': {'qtyStep': '.01', 'minOrderQty': '.01'}}
        engine = dict(deposit_usdt=100, leverage=1, maker_fee=0, taker_fee=0, offsets=[0],
                      weights=[1], mode='SIMPLE', side=1, stop=.05, slippage=0, reinvest=0,
                      allow_entry_on_exit_bar=False, exit='fixed', pnl=.01)
        manifest = dict(market='fixture', period=dict(start_ms=MINUTE, end_ms=11*MINUTE),
                        source='fixture', retrieved_utc='fixture', data={'warm': {}})
        plan = dict(
            validation_start_ms=6*MINUTE, filters={},
            pairs=[dict(id='pair', entry_id='entry', expected_signals=2, engine=engine)],
            take_profits=[
                dict(id='near', engine={'exit': 'fixed', 'pnl': .01}),
                dict(id='far', engine={'exit': 'fixed', 'pnl': .03}),
            ],
            protections=[dict(id='regular')],
            rules=dict(reference_horizon_days=7, strong_reference_peak_usdt=3,
                       loss_limit_usdt=6, drawdown_limit_usdt=10, mean_giveback_limit_usdt=1,
                       minimum_strong_observations=1, strong_median_missed_limit_usdt=5),
        )
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            manifest_path, plan_path, signals_path = (root / name for name in ('data.json', 'plan.json', 'signals.csv'))
            manifest_path.write_text(json.dumps(manifest), encoding='utf-8')
            plan_path.write_text(json.dumps(plan), encoding='utf-8')
            signals_path.write_text(
                f'entry_id,signal_close_ms,signal_close_usdt\nentry,{2*MINUTE},100\nentry,{7*MINUTE},100\n',
                encoding='utf-8',
            )
            with patch('simulator.exit_matrix.load_data',
                       return_value=(rows, [row[:5] for row in rows], {}, instrument, {}, {})):
                run(manifest_path, signals_path, plan_path, root / 'out')
            pair, = json.loads((root / 'out' / 'results.json').read_bytes())['pairs']

            adverse_marks = [row[:5] for row in rows]
            adverse_marks[7][3] = 80
            with patch('simulator.exit_matrix.load_data',
                       return_value=(rows, adverse_marks, {}, instrument, {}, {})):
                run(manifest_path, signals_path, plan_path, root / 'risk')
            rejected, = json.loads((root / 'risk' / 'results.json').read_bytes())['pairs']
            with (root / 'risk' / 'matrix.csv').open(encoding='utf-8', newline='') as report:
                validation_row, = (row for row in csv.DictReader(report) if row['window'] == 'validation')

            plan['pairs'][0]['expected_signals'] = 1
            plan_path.write_text(json.dumps(plan), encoding='utf-8')
            signals_path.write_text(
                f'entry_id,signal_close_ms,signal_close_usdt\nentry,{2*MINUTE},100\n',
                encoding='utf-8',
            )
            with patch('simulator.exit_matrix.load_data',
                       return_value=(rows, [row[:5] for row in rows], {}, instrument, {}, {})):
                run(manifest_path, signals_path, plan_path, root / 'empty')
            empty, = json.loads((root / 'empty' / 'results.json').read_bytes())['pairs']
            with (root / 'empty' / 'matrix.csv').open(encoding='utf-8', newline='') as report:
                empty_row, = (row for row in csv.DictReader(report) if row['window'] == 'validation')

        self.assertEqual(empty['selected_on_training'], 'far/regular')
        self.assertEqual(empty['windows']['validation'], [])
        self.assertEqual(empty['validation_status'], 'UNVERIFIED')
        self.assertEqual(empty['validation_reasons'], ['no_entry_signals'])
        self.assertEqual(empty_row['case'], 'far/regular')
        self.assertEqual(empty_row['validation_status'], 'UNVERIFIED')
        self.assertEqual(json.loads(empty_row['validation_reasons']), ['no_entry_signals'])
        self.assertEqual(rejected['selected_on_training'], 'far/regular')
        self.assertEqual([row['case'] for row in rejected['windows']['validation']], ['far/regular'])
        self.assertEqual(rejected['windows']['validation'][0]['closed'], 0)
        self.assertEqual(rejected['validation_status'], 'REJECTED')
        self.assertEqual(rejected['validation_reason'], 'risk_limits_failed')
        self.assertEqual(rejected['validation_reasons'], [
            'risk_limits_failed', 'adverse_mark_limit_exceeded', 'drawdown_limit_exceeded',
            'insufficient_strong_continuations',
        ])
        self.assertEqual(validation_row['validation_status'], 'REJECTED')
        self.assertEqual(json.loads(validation_row['validation_reasons']), rejected['validation_reasons'])
        self.assertEqual(pair['selected_on_training'], 'far/regular')
        self.assertEqual({row['case'] for row in pair['windows']['train']}, {'near/regular', 'far/regular'})
        self.assertEqual([row['case'] for row in pair['windows']['validation']], ['far/regular'])
        self.assertEqual([row['case'] for row in pair['windows']['year']], ['far/regular'])
        self.assertEqual(pair['validation_status'], 'UNVERIFIED')
        self.assertFalse(pair['selection_validated'])

    def test_external_signal_must_match_last_closed_minute(self):
        rows = [[0, 100, 100, 100, 100]]
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / 'signals.csv'
            path.write_text('entry_id,signal_close_ms,signal_close_usdt\nchosen,60000,100\n',
                            encoding='utf-8')
            signals, _ = read_entry_signals(path, 'chosen', rows, 0, MINUTE)
            self.assertEqual(signals, {MINUTE})
            rows[0][4] = 99
            with self.assertRaisesRegex(ValueError, 'differs from market data'):
                read_entry_signals(path, 'chosen', rows, 0, MINUTE)


if __name__ == '__main__':
    unittest.main()
