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
             on_minute=None, diagnose_at=None, add_events=None, **overrides):
    data = (rows, rows if marks is None else marks, funding or {}, instrument)
    return simulate(data, {minute * MINUTE for minute in entries}, {},
                    dict(BASE_CONFIG, **overrides), 0, len(rows) * MINUTE,
                    on_minute=on_minute, diagnose_at=diagnose_at, add_events=add_events)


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

    def test_first_limit_starts_after_the_signal_and_uses_maker_fee(self):
        for side, limit in ((1, 95), (-1, 105)):
            with self.subTest(side=side):
                rows = bars([100, 100, limit])
                rows[0][2:4] = [110, 90]
                result, trades, _ = run_case(
                    rows, [1], side=side, first_order_offset=0.05, slippage=0.02,
                    maker_fee=0.001, taker_fee=0.004, diagnose_at=MINUTE,
                )
                self.assertEqual(trades, [])
                diagnostic = result['diagnostic']
                self.assertEqual(diagnostic['entry_outcome'], 'limit_entry_submitted')
                self.assertIsNone(diagnostic['position_after'])
                self.assertEqual(diagnostic['pending_entry_after']['limit_price'], limit)
                position = result['open_position']
                self.assertEqual(position['entry_utc'], iso(3 * MINUTE))
                self.assertAlmostEqual(position['average_entry'], limit)
                self.assertAlmostEqual(result['fees'], limit * position['quantity'] * 0.001)
                self.assertIsNone(result['pending_entry'])

    def test_pull_up_cancels_and_waits_for_a_new_signal(self):
        rows = bars([100, 100, 104, 91, 100, 95])
        result, _, _ = run_case(
            rows, [1, 2, 5], first_order_offset=0.05, pull_up=0.03,
            maker_fee=0.001, diagnose_at=3 * MINUTE,
        )
        self.assertEqual(result['raw_entry_signals'], 3)
        self.assertEqual(result['missed'], 1)
        self.assertEqual(result['pull_up_cancellations'], 1)
        self.assertEqual(result['open_position']['entry_utc'], iso(6 * MINUTE))
        self.assertEqual(result['diagnostic']['limit_entry_check']['outcome'], 'pull_up')
        self.assertIsNone(result['diagnostic']['position_after'])
        self.assertIsNone(result['diagnostic']['pending_entry_after'])

    def test_pending_limit_at_end_does_not_create_position_or_fees(self):
        result, trades, _ = run_case(
            bars([100, 99]), [1], first_order_offset=0.05, pull_up=0.03, maker_fee=0.001,
        )
        self.assertEqual(trades, [])
        self.assertEqual(result['open_count'], 0)
        self.assertEqual(result['fees'], 0)
        self.assertEqual(result['pending_entry']['limit_price'], 95)
        self.assertEqual(result['pending_entry']['pull_up_price'], 103)

    def test_both_thresholds_in_one_minute_follow_priority_after_open(self):
        for side in (1, -1):
            rows = bars([100, 100])
            rows[1][2:4] = [106, 94]
            for priority, outcome in (('fill', 'fill'), ('pull_up', 'pull_up')):
                with self.subTest(side=side, priority=priority):
                    result, _, _ = run_case(
                        rows, [1], side=side, first_order_offset=0.05, pull_up=0.03,
                        limit_entry_priority=priority, diagnose_at=2 * MINUTE,
                    )
                    self.assertEqual(result['ambiguous_limit_entries'], 1)
                    self.assertEqual(result['open_count'], int(outcome == 'fill'))
                    self.assertEqual(result['pull_up_cancellations'], int(outcome == 'pull_up'))
                    self.assertEqual(result['diagnostic']['limit_entry_check']['outcome'], outcome)

        rows[1][1] = 94
        result, _, _ = run_case(
            rows, [1], first_order_offset=0.05, pull_up=0.03, limit_entry_priority='pull_up',
        )
        self.assertEqual(result['ambiguous_limit_entries'], 0)
        self.assertEqual(result['open_count'], 1)

    def test_refill_waits_until_following_minute_and_first_limit_uses_a_slot(self):
        rows = bars([100, 80, 80, 80])
        for mode in ('SIMPLE', 'CUSTOM'):
            for resting, expected in ((1, (1, 2, 3)), (2, (2, 4, 4))):
                with self.subTest(mode=mode, resting=resting):
                    config = dict(mode=mode, first_order_offset=0.05, deposit_usdt=400,
                                  offsets=[0, 0.02, 0.04, 0.06], weights=[1, 1, 1, 1],
                                  max_resting_limits=resting)
                    actual = [
                        run_case(rows[:n], [1], **config)[0]['open_position']['filled']
                        for n in (2, 3, 4)
                    ]
                    self.assertEqual(tuple(actual), expected)

    def test_signal_add_waits_for_first_limit_to_have_filled(self):
        result, _, _ = run_case(
            bars([100, 80, 80]), [1], mode='SIGNAL', first_order_offset=0.05,
            offsets=[0, 0.1], weights=[1, 1], diagnose_at=2 * MINUTE,
            add_events={2 * MINUTE, 3 * MINUTE},
        )
        self.assertEqual(result['diagnostic']['position_after']['filled'], 1)
        self.assertEqual(result['open_position']['filled'], 2)

    def test_configured_replay_can_reference_next_open_for_limit_entry(self):
        rows = [[0, 100, 100, 100, 100, 1, 100],
                [MINUTE, 95, 95, 90, 90, 1, 90]]
        entry = {
            'left': {'name': 'Candle', 'tf': 1, 'source': 'CLOSE', 'method': 'closed'},
            'operator': 'gt',
            'right': {'name': 'Constant', 'value': 99},
        }
        config = {
            'period': {'start_ms': 0, 'end_ms': 2 * MINUTE},
            'execution': {'allow_entry_on_exit_bar': False},
            'engine': dict(BASE_CONFIG, first_order_offset=0.05, next_open=True),
            'strategy': {'evaluation_schedule': 'union_closes', 'entry_groups': [[entry]],
                         'exit_groups': [[entry]]},
            'service_fee_model': {'monthly_cap_usdt': 0, 'positive_gross_share': 0},
        }
        result, _, _, _ = replay(config, rows, [row[:5] for row in rows], {}, INSTRUMENT, {})
        self.assertEqual(result['open_position']['entry_utc'], iso(2 * MINUTE))
        self.assertAlmostEqual(result['open_position']['average_entry'], 90.25)

    def test_invalid_limit_settings_fail_before_simulation(self):
        for settings in ({'first_order_offset': -0.01}, {'first_order_offset': 1},
                         {'first_order_offset': float('nan')}, {'pull_up': 0},
                         {'limit_entry_priority': 'unknown'}):
            with self.subTest(settings=settings), self.assertRaises(ValueError):
                run_case(bars([100]), [1], **settings)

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
