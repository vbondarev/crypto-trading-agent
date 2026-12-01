"""Independent price and accounting checks for the minute execution model."""

import unittest
from datetime import datetime, timezone

from simulator.core import simulate
from simulator.indicators import MINUTE, iso
from simulator.run import replay


INSTRUMENT = {
    'priceFilter': {'tickSize': '.01'},
    'lotSizeFilter': {'qtyStep': '.01', 'minOrderQty': '.01', 'minNotionalValue': '5'},
}
BASE_CONFIG = {
    'deposit_usdt': 100, 'leverage': 1, 'maker_fee': 0, 'taker_fee': 0,
    'offsets': [0], 'weights': [1], 'mode': 'CUSTOM', 'side': 1,
    'exit': 'fixed', 'pnl': 0.1, 'stop': None, 'slippage': 0, 'reinvest': 0,
    'allow_entry_on_exit_bar': False,
}


def bars(prices):
    return [[i * MINUTE, p, p, p, p] for i, p in enumerate(prices)]


def run_case(rows, entries, *, marks=None, funding=None, instrument=INSTRUMENT,
             on_minute=None, **overrides):
    data = (rows, rows if marks is None else marks, funding or {}, instrument)
    return simulate(data, {minute * MINUTE for minute in entries}, {},
                    dict(BASE_CONFIG, **overrides), 0, len(rows) * MINUTE,
                    on_minute=on_minute)


class ExecutionTests(unittest.TestCase):
    def test_stop_waits_for_full_grid_then_wins_over_take_profit(self):
        rows = bars([100, 100, 100])
        for row in rows[1:]:
            row[2:4] = [110, 90]

        for side, basis, expected_stop, partial_quantity in (
            (1, 'anchor_additive', 91.00, 2.02),
            (-1, 'last_fill_percent', 109.20, 1.98),
        ):
            with self.subTest(side=side, basis=basis):
                quantities = {}

                def record_quantity(timestamp, equity, realized, quantity, mark):
                    quantities[timestamp] = abs(quantity)

                result, trades, _ = run_case(
                    rows, [1], side=side, deposit_usdt=300, offsets=[0, 0.02, 0.04],
                    weights=[1, 1, 1], max_resting_limits=1, stop=0.05,
                    stop_basis=basis, pnl=0.01, on_minute=record_quantity,
                )
                self.assertAlmostEqual(quantities[2 * MINUTE], partial_quantity)
                self.assertEqual(result['stop_exits'], 1)
                self.assertEqual(len(trades), 1)
                self.assertEqual(trades[0]['filled'], 3)
                self.assertEqual(trades[0]['exit_reason'], 'STOP')
                self.assertEqual(trades[0]['exit_utc'], iso(3 * MINUTE))
                self.assertAlmostEqual(trades[0]['exit_price'], expected_stop)

    def test_fees_funding_reinvestment_and_mark_pnl_reconcile(self):
        rows = bars([100, 100, 110, 100, 100])
        marks = bars([100, 100, 105, 100, 97])
        result, trades, _ = run_case(
            rows, [1, 4], marks=marks, funding={MINUTE: 0.5, 2 * MINUTE: 0.01},
            deposit_usdt=50, leverage=2, maker_fee=0.005, taker_fee=0.01, reinvest=0.2,
        )

        trade, = trades
        self.assertEqual(trade['quantity'], 1)
        self.assertAlmostEqual(trade['price_pnl'], 10)
        self.assertAlmostEqual(trade['fees'], 1.55)
        self.assertAlmostEqual(trade['funding'], -1.05)
        self.assertAlmostEqual(result['realized_net'], 7.40)
        self.assertAlmostEqual(result['budget_final'], 51.69)
        self.assertAlmostEqual(result['open_position']['quantity'], 1.03)
        self.assertAlmostEqual(result['open_net'], -5.1191)
        self.assertAlmostEqual(result['total_net'], 2.2809)
        self.assertAlmostEqual(result['net_floating_mpu'], 5.1191)

    def test_same_bar_reentry_follows_explicit_policy(self):
        rows = bars([100, 110, 121, 121])
        for allowed, closed, blocked in ((False, 1, 1), (True, 2, 0)):
            with self.subTest(allowed=allowed):
                result, trades, _ = run_case(rows, [1, 2, 4], allow_entry_on_exit_bar=allowed)
                self.assertEqual(len(trades), closed)
                self.assertEqual(result['same_bar_reentries_blocked'], blocked)
                self.assertEqual(result['open_position']['entry_utc'], iso(4 * MINUTE))

    def test_exchange_minimums_apply_to_rounded_order(self):
        for min_qty, min_notional in (('.2', '5'), ('.01', '15')):
            with self.subTest(min_qty=min_qty, min_notional=min_notional):
                instrument = {
                    'priceFilter': {'tickSize': '.01'},
                    'lotSizeFilter': {'qtyStep': '.1', 'minOrderQty': min_qty,
                                      'minNotionalValue': min_notional},
                }
                result, _, _ = run_case(bars([100, 100]), [1], instrument=instrument,
                                        deposit_usdt=19.99)
                self.assertEqual(result['closed'] + result['open_count'], 0)
                self.assertEqual(result['rejected'], [
                    {'t': iso(MINUTE), 'order': 0, 'quantity': 0.1},
                ])

    def test_signal_add_rechecks_exchange_minimums_at_fill_price(self):
        rows = bars([100, 83, 78])
        config = dict(BASE_CONFIG, mode='SIGNAL', deposit_usdt=11,
                      offsets=[0, 0.1], weights=[1, 1], taker_fee=0.001)
        result, trades, _ = simulate(
            (rows, rows, {}, INSTRUMENT), {MINUTE}, {}, config, 0, 3 * MINUTE,
            add_events={2 * MINUTE, 3 * MINUTE}, diagnose_at=2 * MINUTE,
        )

        self.assertEqual(trades, [])
        diagnostic = result['diagnostic']
        self.assertEqual(diagnostic['exit_check']['adds_in_minute'], 0)
        self.assertEqual(diagnostic['position_after']['filled'], 1)
        self.assertAlmostEqual(diagnostic['rejected_add']['notional'], 4.98)
        self.assertEqual(result['open_position']['filled'], 2)
        self.assertAlmostEqual(result['open_position']['quantity'], 0.12)
        self.assertAlmostEqual(result['fees'], 0.01046)

    def test_platform_fee_caps_per_month_and_reduces_economic_net(self):
        start = int(datetime(2025, 1, 31, 23, 55, tzinfo=timezone.utc).timestamp() * 1000)
        prices = [100, 110, 100, 110, 100, 110, 110]
        rows = [[start + time, o, h, l, c, 1, c] for time, o, h, l, c in bars(prices)]
        entry = {
            'left': {'name': 'Candle', 'tf': 1, 'source': 'CLOSE', 'method': 'closed'},
            'operator': 'lt',
            'right': {'name': 'Constant', 'value': 101},
        }
        config = {
            'period': {'start_ms': start, 'end_ms': start + len(rows) * MINUTE},
            'execution': {'allow_entry_on_exit_bar': False},
            'engine': BASE_CONFIG,
            'strategy': {'evaluation_schedule': 'union_closes', 'entry_groups': [[entry]],
                         'exit_groups': [[entry]]},
            'service_fee_model': {'monthly_cap_usdt': 3, 'positive_gross_share': 0.2},
        }
        result, _, _, _ = replay(config, rows, rows, {}, INSTRUMENT, {})
        self.assertEqual(result['closed'], 3)
        self.assertAlmostEqual(result['total_net'], 30)
        self.assertAlmostEqual(result['service_fee'], 5)
        self.assertAlmostEqual(result['economic_net'], 25)
