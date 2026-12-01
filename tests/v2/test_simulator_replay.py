"""Regression coverage for several strategies on one prepared market dataset."""
import unittest
from unittest.mock import patch

from simulator.indicators import MINUTE, aggregate
from simulator.run import PreparedReplay, replay, replay_prepared, strategy_schedule
from simulator.signals import ClosedSeries, signal_events


def price_below(minutes, price):
    return {
        'left': {'name': 'Candle', 'tf': minutes, 'source': 'CLOSE', 'method': 'closed'},
        'operator': 'lt',
        'right': {'name': 'Constant', 'value': price},
    }


class PreparedReplayTests(unittest.TestCase):
    def test_batch_reuses_indicators_and_keeps_each_strategy_independent(self):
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

        prepared = PreparedReplay(ClosedSeries(rows, {}), rows, {}, instrument)
        with patch('simulator.signals.aggregate', wraps=aggregate) as aggregate_bars:
            actual = [replay_prepared(case, prepared) for case in strategies]
        self.assertEqual(actual, expected)
        self.assertEqual([call.args[1] for call in aggregate_bars.call_args_list], [240, 60])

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


if __name__ == '__main__':
    unittest.main()
