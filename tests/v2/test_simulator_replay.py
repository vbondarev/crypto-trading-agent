"""Regression coverage for several strategies on one prepared market dataset."""
import unittest
from unittest.mock import patch

from simulator.indicators import MINUTE, aggregate
from simulator.run import PreparedReplay, replay, replay_prepared
from simulator.signals import ClosedSeries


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


if __name__ == '__main__':
    unittest.main()
