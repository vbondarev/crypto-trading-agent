"""Regression coverage for several strategies on one prepared market dataset."""
import unittest
from unittest.mock import patch

from simulator.indicators import MINUTE, aggregate, ema, iso, macd_trend, mfi, psar, rsi
from simulator.run import PreparedReplay, replay, replay_prepared, strategy_schedule
from simulator.signals import ClosedSeries, describe_signal_checks, evaluate_condition, signal_events


def price_below(minutes, price):
    return {
        'left': {'name': 'Candle', 'tf': minutes, 'source': 'CLOSE', 'method': 'closed'},
        'operator': 'lt',
        'right': {'name': 'Constant', 'value': price},
    }


class CrossoverTests(unittest.TestCase):
    def test_both_directions_allow_previous_equality_and_require_a_strict_cross(self):
        prices = [100, 101, 102, 100, 99, 98, 100]
        source = ClosedSeries([[i * MINUTE, p, p, p, p, 1, p] for i, p in enumerate(prices)], {})
        for operator, minute in [('cross_up', 2), ('cross_down', 5)]:
            with self.subTest(operator=operator):
                condition = dict(price_below(1, 100), operator=operator)
                coverage = {}
                self.assertEqual(signal_events([[condition]], source, MINUTE, 8 * MINUTE,
                                               coverage=coverage), {minute * MINUTE})
                self.assertEqual(coverage, {'status': 'INCOMPLETE',
                                            'groups': [{'checked': 7, 'undefined': 1}]})
                for i in range(1, 8):
                    self.assertEqual(evaluate_condition(condition, i * MINUTE, source), i == minute)

    def test_shift_applies_to_both_snapshots_in_diagnostics(self):
        prices = [100, 102, 103, 104]
        source = ClosedSeries([[i * MINUTE, p, p, p, p, 1, p] for i, p in enumerate(prices)], {})
        condition = dict(price_below(1, 100), operator='cross_up')
        condition['left']['shift'] = 1
        groups = [[condition]]
        self.assertEqual(signal_events(groups, source, MINUTE, 5 * MINUTE), {3 * MINUTE})
        check = describe_signal_checks(groups, source, MINUTE, 5 * MINUTE,
                                       3 * MINUTE, 'union_closes')['groups'][0]['filters'][0]
        self.assertTrue(check['matched'])
        self.assertEqual(check['left']['value'], 102)
        self.assertEqual(check['left']['candle_close_utc'], iso(2 * MINUTE))
        self.assertEqual(check['previous_left']['value'], 100)
        self.assertEqual(check['previous_left']['candle_close_utc'], iso(MINUTE))
        self.assertEqual(check['previous_right']['value'], 100)

    def test_faster_group_clock_does_not_repeat_slower_crossover(self):
        prices = [100, 100, 100, 101, 101, 102, 103, 103, 104]
        source = ClosedSeries([[i * MINUTE, p, p, p, p, 1, p] for i, p in enumerate(prices)], {})
        condition = dict(price_below(3, 100), operator='cross_up')
        self.assertEqual(signal_events([[condition]], source, MINUTE, 10 * MINUTE, 'per_group',
                                       group_schedules=[{'mode': 'fixed_closes', 'intervals': [1]}]),
                         {6 * MINUTE})

    def test_mixed_intervals_can_cross_when_either_operand_closes(self):
        closes = [100, 100, 102, 103, 104, 99, 98, 99]
        opens = [100, 100, 101, 101, 105, 105, 97, 97]
        rows = [[i * MINUTE, o, max(o, c), min(o, c), c, 1, c]
                for i, (o, c) in enumerate(zip(opens, closes))]
        source = ClosedSeries(rows, {})
        condition = dict(price_below(1, 100), operator='cross_up',
                         right={'name': 'Candle', 'tf': 2, 'source': 'OPEN', 'method': 'closed'})
        self.assertEqual(signal_events([[condition]], source, MINUTE, 9 * MINUTE),
                         {3 * MINUTE, 8 * MINUTE})
        condition['operator'] = 'cross_down'
        self.assertEqual(signal_events([[condition]], source, MINUTE, 9 * MINUTE), {6 * MINUTE})


class PreparedReplayTests(unittest.TestCase):
    def test_batch_reuses_indicators_and_signals_and_keeps_strategies_independent(self):
        prices = [100.0] * 240 + [90.0] * 240 + [80.0] * 240
        rows = [[i * MINUTE, p, p + 1, p - 1, p, 10.0, 10.0 * p]
                for i, p in enumerate(prices)]
        instrument = {
            'priceFilter': {'tickSize': '.01'},
            'lotSizeFilter': {'qtyStep': '.01', 'minOrderQty': '.01'},
        }
        config = {
            'period': {'start_ms': 0, 'end_ms': len(rows) * MINUTE},
            'execution': {'allow_entry_on_exit_bar': False},
            'engine': {
                'deposit_usdt': 100, 'leverage': 2, 'maker_fee': 0.001,
                'taker_fee': 0.001, 'offsets': [0], 'weights': [1],
                'mode': 'SIMPLE', 'side': -1, 'exit': 'signal',
                'pnl': 0, 'stop': None, 'slippage': 0, 'reinvest': 0.2,
            },
            'service_fee_model': {'monthly_cap_usdt': 0, 'positive_gross_share': 0},
        }
        strategies = [
            dict(config, strategy={
                'evaluation_schedule': 'union_closes',
                'entry_groups': [[price_below(240, 95), price_below(60, entry_price)]],
                'exit_groups': [[price_below(60, 85)]],
            })
            for entry_price in (95, 85)
        ]
        expected = [replay(case, rows, rows, {}, instrument, {}) for case in strategies]
        self.assertNotEqual(expected[0][3], expected[1][3])
        self.assertTrue(expected[0][1])
        changed_engine = dict(strategies[0], engine=dict(config['engine'], stop=0.05, reinvest=0))
        expected_changed = replay(changed_engine, rows, rows, {}, instrument, {})

        prepared = PreparedReplay(ClosedSeries(rows, {}), rows, {}, instrument)
        with (
            patch('simulator.signals.aggregate', wraps=aggregate) as aggregate_bars,
            patch('simulator.run.signal_events', wraps=signal_events) as calculate_signals,
        ):
            actual = [replay_prepared(case, prepared) for case in strategies]
            self.assertEqual(actual, expected)
            actual[0][3].clear()
            self.assertEqual(replay_prepared(changed_engine, prepared), expected_changed)
        self.assertEqual([call.args[1] for call in aggregate_bars.call_args_list], [240, 60])
        self.assertEqual(calculate_signals.call_count, 3)

    def test_cache_distinguishes_period_and_both_kinds_of_clock(self):
        rows = [[i * MINUTE, 100, 100, 100, 100, 1.0, 100.0] for i in range(12)]
        prepared = PreparedReplay(ClosedSeries(rows, {}), rows, {}, {})
        groups = [[price_below(1, 101)]]
        with patch('simulator.run.signal_events', wraps=signal_events) as calculate_signals:
            for start, end in ((0, 12), (3, 12), (3, 9)):
                self.assertEqual(
                    prepared.signal_events(groups, start * MINUTE, end * MINUTE, 'union_closes'),
                    {minute * MINUTE for minute in range(max(start, 1), end)},
                )
            for interval in (2, 3):
                expected = {minute * MINUTE for minute in range(interval, 12, interval)}
                self.assertEqual(prepared.signal_events(
                    groups, 0, 12 * MINUTE, 'legacy_trigger_only', legacy_tf=interval,
                ), expected)
                self.assertEqual(prepared.signal_events(
                    groups, 0, 12 * MINUTE, 'per_group',
                    group_schedules=[{'mode': 'fixed_closes', 'intervals': [interval]}],
                ), expected)
            no_matches = [[price_below(1, 50)]]
            for _ in range(2):
                self.assertFalse(prepared.signal_events(no_matches, 0, 12 * MINUTE, 'union_closes'))
        self.assertEqual(calculate_signals.call_count, 8)
        with self.assertRaisesRegex(ValueError, 'Legacy trigger interval must be a positive integer'):
            prepared.signal_events(groups, 0, 12 * MINUTE, 'legacy_trigger_only', legacy_tf=2.0)

    def test_signal_add_uses_its_own_filter_offset_and_clock(self):
        candles = [
            (100, 100), (98.5, 98.5), (100, 98.5), (100, 99.5),
            (98.5, 98.5), (100, 98), (105, 105), (97, 97),
        ]
        rows = [[i * MINUTE, o, max(o, c), min(o, c), c, 1.0, c]
                for i, (o, c) in enumerate(candles)]
        instrument = {
            'priceFilter': {'tickSize': '.01'},
            'lotSizeFilter': {'qtyStep': '.01', 'minOrderQty': '.01'},
        }
        entry = price_below(1, 99.9)
        entry['operator'] = 'gt'
        add = price_below(1, 99.4)
        add['left']['source'] = 'OPEN'
        add['operator'] = 'gt'
        open_config = {
            'period': {'start_ms': 0, 'end_ms': len(rows) * MINUTE},
            'execution': {'allow_entry_on_exit_bar': False},
            'engine': {
                'deposit_usdt': 60, 'leverage': 3, 'maker_fee': 0,
                'taker_fee': 0, 'offsets': [0, 0.01], 'weights': [0.4, 0.6],
                'mode': 'SIGNAL', 'side': 1, 'exit': 'tp', 'add': 'tp',
                'pnl': 0.04, 'stop': None, 'slippage': 0, 'reinvest': 0,
            },
            'service_fee_model': {'monthly_cap_usdt': 0, 'positive_gross_share': 0},
        }
        groups = {
            'entry_groups': [[entry]],
            'exit_groups': [[price_below(1, 200)]],
            'add_groups': [[add]],
        }
        strategies = (
            dict(groups, evaluation_schedule='union_closes'),
            dict(groups, evaluation_schedule='per_group', group_schedules={
                'entry': [{'mode': 'argument_closes'}],
                'exit': [{'mode': 'argument_closes'}],
                'add': [{'mode': 'fixed_closes', 'intervals': [2]}],
            }),
        )
        prepared = PreparedReplay(ClosedSeries(rows, {}), rows, {}, instrument)
        for strategy, add_minute, add_quantity in zip(strategies, (3, 6), (1.09, 1.10)):
            with self.subTest(schedule=strategy['evaluation_schedule']):
                quantities = {}

                def record_quantity(timestamp, equity, realized, quantity, mark):
                    quantities[timestamp // MINUTE] = quantity

                result, trades, _, _ = replay_prepared(
                    dict(open_config, strategy=strategy), prepared, on_minute=record_quantity,
                )
                self.assertEqual(result['closed'], 1)
                self.assertEqual(trades[0]['filled'], 2)
                self.assertEqual(trades[0]['exit_reason'], 'SIGNAL')
                self.assertEqual([quantities[i] for i in range(1, add_minute)],
                                 [0.72] * (add_minute - 1))
                self.assertAlmostEqual(quantities[add_minute], 0.72 + add_quantity)
                self.assertEqual(quantities[7], 0)

    def test_signal_add_groups_validate_mode_and_schedule(self):
        groups = [[price_below(1, 99)]]
        strategy = {
            'entry_groups': groups, 'exit_groups': groups, 'add_groups': groups,
            'evaluation_schedule': 'per_group',
            'group_schedules': {
                'entry': [{'mode': 'argument_closes'}],
                'exit': [{'mode': 'argument_closes'}],
            },
        }
        with self.assertRaisesRegex(ValueError, 'requires SIGNAL'):
            strategy_schedule(strategy, 'SIMPLE')
        with self.assertRaisesRegex(ValueError, 'group schedules for entry, exit, add'):
            strategy_schedule(strategy, 'SIGNAL')
        with self.assertRaisesRegex(ValueError, 'non-empty filter groups'):
            strategy_schedule(dict(strategy, add_groups=[[]]), 'SIGNAL')

    def test_signal_clocks_reuse_bound_series_with_shifted_and_missing_values(self):
        prices = [100.0] * 4 + [80.0] * 4 + [110.0] * 4
        rows = [[i * MINUTE, price, price, price, price, 1.0, price]
                for i, price in enumerate(prices)]
        shifted = price_below(2, 95)
        shifted['left']['shift'] = 1
        groups = [[shifted], [price_below(1, 90)], [price_below(1, float('nan'))]]
        schedules = [
            ('union_closes', None, None, {5, 6, 7, 8, 9, 10}),
            ('legacy_trigger_only', 3, None, {6, 9}),
            ('per_group', None, [
                {'mode': 'argument_closes'},
                {'mode': 'fixed_closes', 'intervals': [2]},
                {'mode': 'fixed_closes', 'intervals': [3]},
            ], {6, 8, 10}),
        ]
        for mode, legacy_tf, group_schedules, expected in schedules:
            with self.subTest(schedule=mode):
                source = ClosedSeries(rows, {})
                with patch.object(source, 'series', wraps=source.series) as series:
                    signals = signal_events(groups, source, MINUTE, 11 * MINUTE,
                                            mode, legacy_tf, group_schedules)
                self.assertEqual(signals, {minute * MINUTE for minute in expected})
                self.assertEqual(series.call_count, 3)
                cutoff = 9 * MINUTE
                prefix = ClosedSeries(rows[:9], {})
                self.assertEqual(
                    signal_events(groups, prefix, MINUTE, cutoff, mode, legacy_tf, group_schedules),
                    {timestamp for timestamp in signals if timestamp < cutoff},
                )


class AggregationTests(unittest.TestCase):
    def test_skips_partial_gapped_and_off_grid_intervals(self):
        minutes = [2, 4, 6, 10, 12, 14, 16, 17, 18, 20, 22, 24, 26]
        volumes = {18: 1e16, 20: 1.0, 22: 1.0}
        turnovers = {18: 0.1, 20: 0.2, 22: 0.3}
        rows = ([minute * MINUTE, 100 + minute, 101 + minute, 99 + minute,
                 100 + minute, volumes.get(minute, 1), turnovers.get(minute, 1)]
                for minute in minutes)
        self.assertEqual(aggregate(rows, 6, source_minutes=2), [[
            18 * MINUTE, 118, 123, 117, 122, sum(volumes.values()), sum(turnovers.values()),
        ]])

    def test_validates_order_even_when_an_interval_is_incomplete(self):
        row = [MINUTE, 100, 101, 99, 100, 1, 100]
        with self.assertRaisesRegex(ValueError, 'strictly chronological'):
            aggregate([row, row], 6, source_minutes=2)


class IndicatorTests(unittest.TestCase):
    def test_indicator_warm_up_and_values(self):
        prices = [10, 11, 10, 12, 13, 12]
        rows = [[i * MINUTE, p, p, p, p, 1, p] for i, p in enumerate(prices)]
        cases = (
            ('EMA', ema(prices, 3), [None, None, 31/3, 67/6, 145/12, 289/24]),
            ('RSI', rsi(prices, 3), [None, None, None, 75, 900/11, 1800/31]),
            ('MFI', mfi(rows, 3), [None, None, 1100/21, 2300/33, 2500/35, 2500/37]),
            ('MACD', macd_trend(prices, 2, 3, 2), [None, None, None, 7/36, 19/162, -97/1944]),
        )
        for name, actual, expected in cases:
            with self.subTest(indicator=name):
                self.assertEqual(len(actual), len(expected))
                for value, target in zip(actual, expected):
                    if target is None:
                        self.assertIsNone(value)
                    else:
                        self.assertAlmostEqual(value, target)

    def test_mfi_ignores_equal_typical_prices_with_different_ohlc(self):
        first = [77.94, 77.53, 77.57]
        second = [77.89, 77.51, 77.64]
        for previous, current in ((first, second), (second, first)):
            with self.subTest(previous=previous, current=current):
                rows = [[i * MINUTE, close, high, low, close, 121969.6, 0]
                        for i, (high, low, close) in enumerate((previous, current))]
                self.assertEqual(mfi(rows, 2), [None, 50])

    def test_mfi_keeps_price_changes_smaller_than_one_cent(self):
        prices = [0.00001234, 0.00001235, 0.00001234]
        rows = [[i * MINUTE, price, price, price, price, 1, price]
                for i, price in enumerate(prices)]
        result = mfi(rows, 3)
        self.assertEqual(result[:2], [None, None])
        self.assertAlmostEqual(result[2], 100 * 1235 / (1235 + 1234))

    def test_sar_reverses_in_both_directions(self):
        prices = [10, 12, 13, 9, 8, 15]
        rows = [[i * MINUTE, p, p + 1, p - 1, p, 1, p] for i, p in enumerate(prices)]
        self.assertEqual(psar(rows, 0.02, 0.02, 0.2), [None, 9, 9, 14, 14, 7])

    def test_sar_uses_previous_trend_extreme_on_reversal(self):
        cases = (
            ('down to up', [(10, 8, 9), (9, 7, 8), (11, 6, 8)], [None, 10, 7]),
            ('up to down', [(12, 10, 11), (13, 11, 12), (14, 9, 12)], [None, 10, 13]),
        )
        for direction, candles, expected in cases:
            with self.subTest(direction=direction):
                rows = [[i * MINUTE, close, high, low, close, 1, close]
                        for i, (high, low, close) in enumerate(candles)]
                self.assertEqual(psar(rows, 0.02, 0.02, 0.2), expected)


if __name__ == '__main__':
    unittest.main()
