"""Verify execution-based profit retention and common-reference coverage."""

import csv
import tempfile
import unittest
from pathlib import Path

from simulator.indicators import MINUTE
from simulator.retention import compare, measure_reference, read_entry_signals


class RetentionTests(unittest.TestCase):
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
