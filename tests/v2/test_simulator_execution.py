"""Independent price and accounting checks for the minute execution model."""

import unittest
from datetime import datetime, timezone
from itertools import product

from simulator.core import simulate
from simulator.indicators import MINUTE, iso
from simulator.run import PreparedReplay, replay, replay_prepared, strategy_schedule
from simulator.signals import ClosedSeries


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
             on_minute=None, diagnose_at=None, add_events=None, stop_events=None, exits=None,
             track_retention=False, full_candle=False, track_reference_mpu=False, **overrides):
    data = (rows, rows if marks is None else marks, funding or {}, instrument)
    return simulate(data, {minute * MINUTE for minute in entries}, exits or {},
                    dict(BASE_CONFIG, **overrides), 0, len(rows) * MINUTE,
                    on_minute=on_minute, diagnose_at=diagnose_at, add_events=add_events,
                    stop_events=stop_events, track_retention=track_retention, full_candle=full_candle,
                    track_reference_mpu=track_reference_mpu)


class VelesExitTests(unittest.TestCase):

    def test_custom_stop_can_use_actual_last_fill_and_preserve_legacy_default(self):
        rows = bars([100, 98.6, 96])
        rows[2][3] = 95.8
        grid = dict(offsets=[0, .0135], weights=[.71, .29], stop=.0275)
        legacy, legacy_trades, _ = run_case(rows, [1], diagnose_at=3*MINUTE, **grid)
        veles, veles_trades, _ = run_case(rows, [1], diagnose_at=3*MINUTE,
                                         stop_basis='last_fill_percent', **grid)
        self.assertEqual(legacy_trades[0]['exit_price'], 95.90)
        self.assertEqual(veles_trades[0]['exit_price'], 95.93)
        self.assertEqual(legacy['diagnostic']['exit_check']['ordinary_stop_basis'], 'anchor_additive')
        self.assertEqual(veles['diagnostic']['exit_check']['ordinary_stop_basis'], 'last_fill_percent')

    def test_rejected_initial_entry_still_reports_equity_and_trace(self):
        equity_samples = []
        result, trades, curve = run_case(
            bars([100]), [1], deposit_usdt=1, diagnose_at=MINUTE,
            on_minute=lambda *point: equity_samples.append(point),
        )
        self.assertEqual(trades, [])
        self.assertEqual(result['open_net'], 0)
        self.assertEqual(result['diagnostic']['entry_outcome'], 'grid_rejected')
        self.assertEqual(len(equity_samples), 1)
        self.assertEqual(curve[-1]['total_net'], 0)

    def test_new_market_position_reports_notional_and_marked_cost_at_cutoff(self):
        result, _, _ = run_case(bars([100]), [1], taker_fee=.01)
        self.assertEqual(result['max_notional'], 100)
        self.assertEqual(result['net_floating_mpu'], 2)

    def test_next_open_entry_uses_mark_of_the_actual_execution(self):
        seen = []
        result, _, _ = run_case(
            bars([100, 110]), [1], next_open=True,
            on_minute=lambda *row: seen.append(row),
        )
        self.assertEqual(result['equity_dd'], 0)
        self.assertEqual(seen[0], (MINUTE, 0, 0, .9, 110))

    def test_funding_boundary_includes_a_previously_filled_limit_order(self):
        rows = bars([100, 95, 100])
        result, _, _ = run_case(rows, [1], first_order_offset=.05,
                                funding={2*MINUTE: .01})
        self.assertAlmostEqual(result['funding'], -1.05)

    def test_funding_boundary_uses_position_before_the_next_open_add(self):
        rows = bars([100, 90, 87, 90])
        result, _, _ = run_case(
            rows, [1], next_open=True, mode='SIGNAL', offsets=[0, .02],
            weights=[1, 1], add_events={3*MINUTE}, funding={3*MINUTE: .01},
        )
        self.assertEqual(result['open_position']['filled'], 2)
        self.assertAlmostEqual(result['funding'], -.495)

    def test_drawdown_includes_the_known_opening_mark_peak(self):
        rows = bars([100, 90])
        rows[1] = [MINUTE, 130, 130, 90, 90]
        result, _, _ = run_case(rows, [1], pnl=.50)
        self.assertEqual(result['equity_dd'], 40)

    def test_next_open_signal_stop_uses_mark_for_floating_loss(self):
        rows = bars([100, 100, 80])
        result, trades, _ = run_case(
            rows, [1], marks=bars([100, 100, 100]), next_open=True,
            signal_stop={'offset': None}, stop_events={2*MINUTE},
        )
        self.assertEqual(trades[0]['net'], -20)
        self.assertEqual(result['net_floating_mpu'], 0)
        self.assertEqual(result['equity_dd'], 20)

    def test_next_open_mark_revalues_old_quantity_before_signal_add(self):
        result, _, _ = run_case(
            bars([100, 100, 97, 80]), [1], marks=bars([100, 100, 100, 90]),
            next_open=True, mode='SIGNAL', offsets=[0, .02], weights=[1, 1],
            add_events={3*MINUTE},
        )
        self.assertEqual(result['open_position']['filled'], 2)
        self.assertEqual(result['net_floating_mpu'], 5)
        self.assertEqual(result['equity_dd'], 5)

    def test_rejected_next_open_add_keeps_the_new_mark_for_valuation(self):
        instrument = dict(INSTRUMENT, lotSizeFilter=dict(INSTRUMENT['lotSizeFilter'], minOrderQty='.3'))
        equity = []
        result, _, _ = run_case(
            bars([100, 100, 97, 200]), [1], marks=bars([100, 100, 100, 200]),
            next_open=True, mode='SIGNAL', offsets=[0, .02], weights=[1, 1],
            add_events={3*MINUTE}, pnl=2, instrument=instrument,
            on_minute=lambda *point: equity.append(point),
        )
        self.assertEqual(len(result['rejected_adds']), 1)
        self.assertEqual(result['open_position']['filled'], 1)
        self.assertEqual(result['equity_dd'], 0)
        self.assertEqual(equity[2], (3*MINUTE, 50, 0, .5, 200))

    def test_next_open_signal_exit_preserves_the_previous_mark_close_peak(self):
        rows = bars([100, 100, 100])
        marks = bars([100, 130, 100])
        marks[1][1:4] = [100, 130, 100]
        result, trades, _ = run_case(
            rows, [1], marks=marks, next_open=True, signal_stop={'offset': None},
            stop_events={2*MINUTE},
        )
        self.assertEqual(trades[0]['net'], 0)
        self.assertEqual(result['equity_dd'], 30)

    def test_limit_entry_filled_at_open_uses_known_mark_for_the_peak(self):
        rows = bars([100, 90])
        rows[1][1:4] = [94, 95, 90]
        marks = bars([100, 90])
        marks[1][1:4] = [120, 120, 90]
        result, _, _ = run_case(rows, [1], marks=marks, first_order_offset=.05, pnl=.50)
        self.assertAlmostEqual(result['equity_dd'], 31.5)

    def test_immediately_filled_stop_has_no_hypothetical_favorable_peak(self):
        rows = bars([100, 94])
        result, trades, _ = run_case(rows, [1], marks=bars([100, 130]), stop=.05)
        self.assertEqual(trades[0]['exit_price'], 94)
        self.assertEqual(result['equity_dd'], 6)

    def test_gap_stop_keeps_known_mark_at_the_open(self):
        rows = bars([100, 94])
        marks = bars([100, 80])
        result, trades, _ = run_case(rows, [1], marks=marks, stop=.05)
        self.assertEqual(trades[0]['exit_price'], 94)
        self.assertEqual(result['net_floating_mpu'], 20)
        self.assertEqual(result['equity_dd'], 20)

    def test_close_stop_keeps_intraminute_mark_drawdown(self):
        rows = bars([100, 94])
        marks = [rows[0], [MINUTE, 100, 100, 80, 94]]
        result, trades, _ = run_case(rows, [1], marks=marks, stop=.05, stop_close=True)
        self.assertEqual(trades[0]['exit_reason'], 'STOP')
        self.assertEqual(result['net_floating_mpu'], 20)
        self.assertEqual(result['equity_dd'], 20)

    def test_exact_signal_profit_gate(self):
        rows = bars([100, 100.1])
        _, trades, _ = simulate(
            (rows, rows, {}, INSTRUMENT), {MINUTE}, {'signal': {2*MINUTE}},
            dict(BASE_CONFIG, exit='signal', pnl=.001), 0, 2*MINUTE,
        )
        self.assertEqual(trades[0]['exit_reason'], 'SIGNAL')

    def test_short_stop_fills_on_exact_touch_of_rounded_down_level(self):
        instrument = dict(INSTRUMENT, priceFilter={'tickSize': '.0001'})
        rows = bars([1.4159, 1.4859, 1.4860, 1.4867])
        rows[1][2] = 1.4865
        rows[2][2] = 1.4866
        _, trades, _ = run_case(
            rows, [1], instrument=instrument, side=-1,
            stop=.05, stop_basis='last_fill_percent',
        )
        trade, = trades
        self.assertEqual(trade['exit_reason'], 'STOP')
        self.assertEqual(trade['exit_price'], 1.4866)
        self.assertEqual(trade['exit_utc'], iso(3 * MINUTE))

    def test_short_grid_sizes_limit_adds_before_rounding_prices(self):
        instrument = dict(INSTRUMENT, priceFilter={'tickSize': '.0001'},
                          lotSizeFilter=dict(INSTRUMENT['lotSizeFilter'], qtyStep='.1'))
        cases = (
            (1.3087, [(1.3087, 38.9), (1.3283, 22.9)]),
            (1.3926, [(1.3926, 36.5), (1.4134, 21.6), (1.4343, 14.1)]),
        )
        for entry, fills in cases:
            with self.subTest(entry=entry):
                rows = bars([entry] * len(fills))
                for row, (price, _) in zip(rows, fills, strict=True):
                    row[2] = price
                result, _, _ = run_case(
                    rows, [1], instrument=instrument, side=-1, limit_rounding='floor',
                    deposit_usdt=20.3677, leverage=5,
                    offsets=[0, .015, .03], weights=[.5, .3, .2],
                )
                position = result['open_position']
                quantity = sum(qty for _, qty in fills)
                cost = sum(price * qty for price, qty in fills)
                self.assertEqual(position['filled'], len(fills))
                self.assertAlmostEqual(position['quantity'], quantity)
                self.assertAlmostEqual(position['average_entry'], cost / quantity)

    def test_disabled_signal_profit_threshold_can_exit_at_a_loss(self):
        rows = bars([100, 98, 101])
        events = {'indicator': {2*MINUTE, 3*MINUTE}}
        for gate, expected in ((None, 98), (0, 101)):
            with self.subTest(gate=gate):
                config = dict(BASE_CONFIG, exit='indicator', pnl=gate)
                result, trades, _ = simulate((rows, rows, {}, INSTRUMENT), {MINUTE}, events,
                                        config, 0, 3*MINUTE)
                self.assertEqual(trades[0]['exit_reason'], 'SIGNAL')
                self.assertEqual(trades[0]['exit_price'], expected)
                self.assertEqual(result['blocked_take_profit_signals'], int(gate is not None))
                self.assertEqual(result['stop_exits_after_blocked_take_profit'], 0)
        with self.assertRaisesRegex(ValueError, 'numeric pnl target'):
            run_case(rows, [1], pnl=None)

    def test_reports_stop_after_a_profit_threshold_blocked_the_exit(self):
        rows = bars([100, 98, 94])
        config = dict(BASE_CONFIG, exit='indicator', pnl=.002, stop=.05)
        events = {'indicator': {2*MINUTE, 3*MINUTE}}

        result, trades, _ = simulate((rows, rows, {}, INSTRUMENT), {MINUTE}, events,
                                     config, 0, 3*MINUTE)

        self.assertEqual(trades[0]['exit_reason'], 'STOP')
        self.assertEqual(result['blocked_take_profit_signals'], 1)
        self.assertEqual(result['stop_exits_after_blocked_take_profit'], 1)

    def test_active_full_take_on_open_precedes_stops_and_later_extremes(self):
        for side in (1, -1):
            with self.subTest(side=side):
                rows = bars([100, 100-3*side])
                rows[1][1:4] = [100+2*side, 110, 90]
                result, trades, _ = run_case(
                    rows, [1], side=side, stop=.05, pnl=.01,
                    signal_stop={'offset': -.01}, stop_events={2*MINUTE}, diagnose_at=2*MINUTE,
                )
                trade, = trades
                self.assertEqual((trade['exit_reason'], trade['exit_price']), ('TP', 100+side))
                self.assertEqual(trade['mpu'], 0)
                self.assertEqual(result['equity_dd'], 0)
                self.assertEqual(result['diagnostic']['exit_check']['exit_phase'], 'open')

    def test_opening_fixed_take_uses_trade_close_for_veles_mpu_in_full_candle(self):
        cases = product((1, -1), ((.5, 0), (-3, 6)), (True, False))
        for side, (close_move, loss), full_candle in cases:
            with self.subTest(side=side, close_move=close_move, full_candle=full_candle):
                rows = bars([100, 100 + side * close_move])
                rows[1][1:4] = [100 + side * 2, 106, 94]
                marks = [row.copy() for row in rows]
                marks[1][4] = 100

                result, trades, _ = run_case(
                    rows, [1], marks=marks, side=side, full_candle=full_candle,
                    deposit_usdt=200, pnl=.01, stop=.05, diagnose_at=2*MINUTE,
                )

                trade, = trades
                self.assertEqual((trade['exit_reason'], trade['exit_price']), ('TP', 100 + side))
                self.assertEqual(result['diagnostic']['exit_check']['exit_phase'], 'open')
                self.assertEqual(result['minute_close_mpu_usdt'], loss if full_candle else 0)
                self.assertEqual(trade['mpu'], 0)
                self.assertEqual(result['equity_dd'], 0)

    def test_full_candle_prioritizes_touched_limit_add_over_active_take_at_open(self):
        cases = product((1, -1), (1, 2), (True, False))
        for side, opening_move, touches_add in cases:
            with self.subTest(side=side, opening_move=opening_move, touches_add=touches_add):
                opening = 100 + side * opening_move
                adverse = 100 - side * (2 if touches_add else 1)
                rows = bars([100, 100, 100 + side * 2])
                rows[1][1:4] = [opening, max(opening, adverse), min(opening, adverse)]

                result, trades, _ = run_case(
                    rows, [1], side=side, full_candle=True, pnl=.01, deposit_usdt=200,
                    offsets=[0, .02], weights=[.5, .5], diagnose_at=2*MINUTE,
                )

                trade, = trades
                diagnostic = result['diagnostic']
                self.assertEqual(trade['exit_reason'], 'TP')
                if touches_add:
                    self.assertNotIn('take_at_open', diagnostic)
                    self.assertEqual(diagnostic['exit_check']['adds_in_minute'], 1)
                    self.assertIsNone(diagnostic['exit_check']['exit_reason'])
                    self.assertEqual(trade['filled'], 2)
                    self.assertEqual(trade['exit_utc'], iso(3*MINUTE))
                    self.assertEqual(trade['exit_price'], diagnostic['exit_check']['fixed_tp_price'])
                else:
                    self.assertEqual(diagnostic['exit_check']['exit_phase'], 'open')
                    self.assertEqual(trade['filled'], 1)
                    self.assertEqual(trade['exit_utc'], iso(2*MINUTE))
                    self.assertEqual(trade['exit_price'], 100 + side)

    def test_active_partial_take_on_open_preserves_funding_and_stops_only_remainder(self):
        for side in (1, -1):
            with self.subTest(side=side):
                rows = bars([100, 100, 100-3*side])
                rows[2][1:4] = [100+2*side, 110, 90]
                states = {}
                marks = [row.copy() for row in rows]
                marks[2][3 if side == 1 else 2] = 100-20*side
                result, trades, _ = run_case(
                    rows, [1], marks=marks, side=side, exit='partial', maker_fee=.001, taker_fee=.002,
                    take_profits=[{'offset': .01, 'share': .5}, {'offset': .03, 'share': .5}],
                    signal_stop={'offset': -.01}, stop_events={3*MINUTE}, funding={2*MINUTE: .001},
                    track_reference_mpu=True,
                    on_minute=lambda stamp, equity, _, qty, __: states.update({stamp: (equity, qty)}),
                )
                trade, = trades
                legs = trade['exit_fills']
                self.assertEqual([(leg['reason'], leg['price'], leg['quantity']) for leg in legs],
                                 [('TP', 100+side, .5), ('SIGNAL_STOP', 100-3*side, .5)])
                self.assertAlmostEqual(trade['mpu'], -4.5)
                basis = result['minute_close_mpu_basis']
                self.assertEqual(float(basis['loss_usdt']), 1)
                self.assertEqual(float(basis['position_notional_usdt']), 50)
                mark_low = 100-20*side
                remaining_mark_loss = (10 + .1 + .5*mark_low*.002 + side*(100+2*side)*.0005)
                initial_take_net = .5 - .1 - .5*(100+side)*.001 - side*(100+2*side)*.0005
                self.assertAlmostEqual(result['net_floating_mpu'], remaining_mark_loss-initial_take_net)
                self.assertAlmostEqual(trade['funding'], -side*(100+2*side)*.001)
                self.assertAlmostEqual(trade['fees'], .2 + .5*(100+side)*.001 + .5*(100-3*side)*.002)
                self.assertAlmostEqual(trade['net'], sum(leg['net'] for leg in legs))
                self.assertAlmostEqual(states[3*MINUTE][0], result['total_net'])
                self.assertEqual(states[3*MINUTE][1], 0)

    def test_active_partial_take_on_open_cancels_adds_and_defers_new_break_even(self):
        rows = bars([100, 98, 98])
        rows[1][1:4] = [102, 103, 94]
        settings = dict(deposit_usdt=200, offsets=[0, .05], weights=[1, 1], exit='partial',
                        take_profits=[{'offset': .01, 'share': .5}, {'offset': .04, 'share': .5}])
        protected, trades, _ = run_case(
            rows, [1], break_even={'basis': 'average', 'offset': 0}, **settings,
        )
        trade, = trades
        self.assertEqual([leg['utc'] for leg in trade['exit_fills']], [iso(2*MINUTE), iso(3*MINUTE)])
        self.assertEqual(trade['exit_reason'], 'BREAK_EVEN')
        self.assertEqual(trade['filled'], 1)
        self.assertEqual(protected['partial_tp_fills'], 1)

        unprotected, trades, _ = run_case(rows, [1], **settings)
        self.assertEqual(trades, [])
        self.assertEqual(unprotected['open_position']['filled'], 2)

    def test_opening_partial_take_leaves_ordinary_stop_available_after_limit_add(self):
        rows = bars([100, 89])
        rows[1][1:4] = [102, 103, 88]
        _, trades, _ = run_case(
            rows, [1], deposit_usdt=200, offsets=[0, .05], weights=[1, 1],
            stop=.05, stop_close=True, exit='partial',
            take_profits=[{'offset': .01, 'share': .5}, {'offset': .04, 'share': .5}],
        )
        trade, = trades
        self.assertEqual(trade['filled'], 2)
        self.assertEqual([(leg['reason'], leg['price'], leg['quantity'])
                          for leg in trade['exit_fills']], [('TP', 101, .5), ('STOP', 89, 1.55)])

    def test_resting_take_precedes_signal_add_at_next_open(self):
        rows = bars([100, 95, 101.01])
        rows[1][1:4] = [100, 100, 95]
        settings = dict(deposit_usdt=200, offsets=[0, .05], weights=[1, 1],
                        mode='SIGNAL', next_open=True, add_events={2*MINUTE})
        result, trades, _ = run_case(rows, [1], pnl=.01, **settings)
        trade, = trades
        self.assertEqual((trade['exit_reason'], trade['exit_price'], trade['filled']), ('TP', 101, 1))
        self.assertEqual(result['rejected_adds'], [])

        takes = [{'offset': .01, 'share': .5}, {'offset': .04, 'share': .5}]
        for protection in (None, {'basis': 'average', 'offset': 0}):
            with self.subTest(protection=protection):
                result, trades, _ = run_case(rows, [1], exit='partial', take_profits=takes,
                                              break_even=protection, **settings)
                self.assertEqual(trades, [])
                position = result['open_position']
                take, = position['exit_fills']
                self.assertEqual((take['price'], take['quantity']), (101, .5))
                self.assertEqual(position['filled'], 1 if protection else 2)

        rows[2][1:5] = [102, 103, 90, 94]
        result, trades, _ = run_case(
            rows, [1], exit='partial', take_profits=takes, stop=.05, funding={2*MINUTE: .001},
            diagnose_at=3*MINUTE, **settings,
        )
        trade, = trades
        self.assertEqual((trade['exit_reason'], trade['exit_price'], trade['filled']), ('STOP', 96.9, 2))
        take, stop = trade['exit_fills']
        self.assertEqual((take['reason'], take['price'], take['quantity']), ('TP', 101, .5))
        self.assertEqual((stop['reason'], stop['price']), ('STOP', 96.9))
        self.assertAlmostEqual(stop['quantity'], 1.48)
        self.assertAlmostEqual(trade['funding'], -.102)
        self.assertAlmostEqual(trade['net'], take['net'] + stop['net'])
        self.assertEqual(result['open_count'], 0)
        self.assertEqual(result['diagnostic']['exit_check']['adds_in_minute'], 1)
        self.assertEqual(result['diagnostic']['signal_add_fill']['signal_utc'], iso(2*MINUTE))

    def test_partial_take_counts_an_exact_tick_only(self):
        cases = ((1, False, 71.61, 72.32), (-1, False, 73.05, 72.32), (-1, True, 73.05, 72.31))
        for side, full_candle, entry, level in cases:
            for reached in (True, False):
                with self.subTest(side=side, full_candle=full_candle, reached=reached):
                    rows = bars([entry, entry])
                    rows[1][2 if side == 1 else 3] = level if reached else round(level-side*.01, 2)
                    result, trades, _ = run_case(
                        rows, [1], side=side, exit='partial', full_candle=full_candle,
                        take_profits=[{'offset': .01, 'share': .5}, {'offset': .03, 'share': .5}],
                    )
                    self.assertEqual(trades, [])
                    self.assertEqual(result['partial_tp_fills'], int(reached))
                    if reached:
                        self.assertEqual(result['open_position']['exit_fills'][0]['price'], level)

    def test_full_candle_short_partial_take_prices_match_december_veles_fills(self):
        # A preceding candle and the TP1 candle for each first December discrepancy.
        cases = (
            ('AVAXUSDT', '.001', '.1', 6.677, 7.4, 6.643, 3.7,
             [6.652, 6.652, 6.648, 6.648], [6.648, 6.648, 6.643, 6.646]),
            ('DOGEUSDT', '.00001', '1', .05884, 849, .05854, 424,
             [.05869, .05873, .05866, .05866], [.05866, .05867, .05853, .05853]),
        )
        for symbol, tick, qty_step, entry, size, target, take_size, before_take, take_bar in cases:
            with self.subTest(symbol=symbol):
                instrument = dict(INSTRUMENT, priceFilter={'tickSize': tick},
                                  lotSizeFilter=dict(INSTRUMENT['lotSizeFilter'], qtyStep=qty_step))
                rows = bars([entry, entry, entry])
                rows[1][1:5] = before_take
                rows[2][1:5] = take_bar
                result, trades, _ = run_case(
                    rows, [1], instrument=instrument, side=-1, full_candle=True,
                    deposit_usdt=entry * size, exit='partial',
                    take_profits=[{'offset': .005, 'share': .5}, {'offset': .01, 'share': .5}],
                )
                self.assertEqual(trades, [])
                take, = result['open_position']['exit_fills']
                self.assertEqual((take['utc'], take['price']), (iso(3 * MINUTE), target))
                self.assertAlmostEqual(take['quantity'], take_size)

    def test_next_open_outside_window_defers_entry_and_exits(self):
        for config, entries, exits, stop_events, action in (
            ({}, {2*MINUTE}, {}, None, 'entry'),
            ({'first_order_offset': .01}, {2*MINUTE}, {}, None, 'entry'),
            ({'exit': 'indicator', 'pnl': None}, {MINUTE}, {'indicator': {2*MINUTE}},
             None, 'signal_take_profit'),
            ({'signal_stop': {'offset': None}}, {MINUTE}, {}, {2*MINUTE}, 'signal_stop'),
        ):
            with self.subTest(config=config, action=action):
                settings = dict(BASE_CONFIG, next_open=True, **config)
                outputs = []
                for outside in (120, 150):
                    rows = bars([100, 100, outside])
                    outputs.append(simulate((rows, rows, {}, INSTRUMENT), entries, exits,
                                            settings, 0, 2*MINUTE, stop_events=stop_events,
                                            diagnose_at=2*MINUTE))
                self.assertEqual(outputs[0], outputs[1])
                result, trades, _ = outputs[0]
                self.assertEqual(trades, [])
                self.assertEqual(result['total_net'], 0)
                self.assertEqual(result['next_open_deferrals'], [dict(t=iso(2*MINUTE), action=action)])
                self.assertEqual(result['open_count'], int(action != 'entry'))
                self.assertEqual(result['rejected'], [])

    def test_only_selected_market_action_is_deferred_at_cutoff(self):
        rows = bars([100, 95, 130])
        rows[1][1:4] = [100, 100, 95]
        for exit_config, exits, stops, action in (
            ({}, {}, None, 'signal_add'),
            ({'exit': 'indicator', 'pnl': None}, {'indicator': {2*MINUTE}},
             None, 'signal_take_profit'),
            ({'signal_stop': {'offset': None}}, {}, {2*MINUTE}, 'signal_stop'),
        ):
            with self.subTest(action=action):
                settings = dict(BASE_CONFIG, mode='SIGNAL', deposit_usdt=200,
                                offsets=[0, .05], weights=[1, 1], next_open=True)
                settings.update(exit_config)
                result, trades, _ = simulate(
                    (rows, rows, {}, INSTRUMENT), {MINUTE}, exits, settings, 0, 2*MINUTE,
                    add_events={2*MINUTE}, stop_events=stops, diagnose_at=2*MINUTE,
                )
                self.assertEqual(trades, [])
                self.assertEqual(result['fees'], 0)
                self.assertEqual(result['realized_net'], 0)
                self.assertEqual(result['open_position']['filled'], 1)
                self.assertEqual(result['next_open_deferrals'], [dict(t=iso(2*MINUTE), action=action)])

    def test_signal_take_cancels_only_still_pending_first_entry(self):
        for allow in (False, True):
            with self.subTest(allow=allow):
                config = dict(BASE_CONFIG, exit='indicator', pnl=.1, first_order_offset=.05,
                              allow_entry_on_exit_bar=allow)
                rows = bars([100, 100, 94])
                result, trades, _ = simulate(
                    (rows, rows, {}, INSTRUMENT), {MINUTE, 2*MINUTE}, {'indicator': {2*MINUTE}},
                    config, 0, 3*MINUTE, diagnose_at=2*MINUTE,
                )
                self.assertEqual(trades, [])
                self.assertEqual(result['pull_up_cancellations'], 0)
                self.assertEqual(result['raw_entry_signals'], 2)
                self.assertEqual(result['open_count'], int(allow))
                cancellation, = result['signal_exit_cancellations']
                self.assertEqual(cancellation['entry_signal_utc'], iso(MINUTE))
                self.assertEqual(cancellation['t'], iso(2*MINUTE))
                self.assertEqual(result['same_bar_reentries_blocked'], int(not allow))

        filled = bars([100, 94, 94])
        result, trades, _ = simulate(
            (filled, filled, {}, INSTRUMENT), {MINUTE}, {'indicator': {2*MINUTE}},
            config, 0, 3*MINUTE,
        )
        self.assertEqual(trades, [])
        self.assertEqual(result['open_count'], 1)
        self.assertEqual(result['blocked_take_profit_signals'], 1)
        self.assertEqual(result['signal_exit_cancellations'], [])

    def test_full_candle_signal_take_preserves_pending_limit(self):
        rows = bars([100, 106, 95, 105])
        result, trades, _ = run_case(
            rows, [1], exits={'indicator': {2 * MINUTE, 4 * MINUTE}},
            exit='indicator', pnl=None, first_order_offset=.05, full_candle=True,
            diagnose_at=2 * MINUTE,
        )

        diagnostic = result['diagnostic']
        self.assertEqual(diagnostic['pending_entry_before']['signal_utc'], iso(MINUTE))
        self.assertEqual(diagnostic['pending_entry_before']['limit_price'], 95)
        self.assertEqual(diagnostic['pending_entry_after'], diagnostic['pending_entry_before'])
        self.assertEqual(result['signal_exit_cancellations'], [])
        trade, = trades
        self.assertEqual((trade['entry_utc'], trade['average_entry']), (iso(3 * MINUTE), 95))
        self.assertEqual((trade['exit_utc'], trade['exit_price'], trade['exit_reason']),
                         (iso(4 * MINUTE), 105, 'SIGNAL'))

    def test_pull_up_cancellation_is_counted_once_with_simultaneous_take_signal(self):
        config = dict(BASE_CONFIG, exit='indicator', pnl=None, first_order_offset=.05, pull_up=.02)
        rows = bars([100, 103, 94])
        result, trades, _ = simulate(
            (rows, rows, {}, INSTRUMENT), {MINUTE}, {'indicator': {2*MINUTE}}, config, 0, 3*MINUTE,
        )
        self.assertEqual(trades, [])
        self.assertEqual(result['pull_up_cancellations'], 1)
        self.assertEqual(result['signal_exit_cancellations'], [])
        self.assertEqual(result['fees'], 0)

    def test_simple_take_uses_veles_price_step_and_exits_on_an_exact_touch(self):
        for entry, target in ((126.88, 128.14), (71.61, 72.32)):
            with self.subTest(entry=entry):
                rows = bars([entry, entry])
                rows[1][2] = target

                result, trades, _ = run_case(rows, [1], pnl=0.01)

                self.assertEqual(result['closed'], 1)
                self.assertEqual(trades[0]['exit_price'], target)
                self.assertEqual(trades[0]['exit_utc'], iso(2 * MINUTE))

    def test_sol_control_takes_before_add_and_next_level_waits(self):
        instrument = dict(INSTRUMENT, lotSizeFilter={'qtyStep': '.1', 'minOrderQty': '.1',
                                                     'minNotionalValue': '5'})
        rows = bars([71.46, 71.81, 72.17])
        rows[1][2] = 73.0
        result, trades, _ = run_case(
            rows, [1], instrument=instrument, offsets=[0, .4], weights=[.5, .5],
            exit='partial', take_profits=[{'offset': .005, 'share': .5},
                                         {'offset': .01, 'share': .5}],
        )
        trade, = trades
        self.assertEqual(trade['filled'], 1)
        self.assertEqual(result['partial_tp_fills'], 1)
        self.assertEqual([fill['utc'] for fill in trade['exit_fills']], [iso(2*MINUTE), iso(3*MINUTE)])
        self.assertEqual([round(fill['price'], 2) for fill in trade['exit_fills']], [71.81, 72.17])
        for leg in trade['exit_fills']:
            self.assertAlmostEqual(leg['quantity'], .3)

    def test_first_take_arms_break_even_next_minute_and_cancels_adds(self):
        rows = bars([100, 103, 95])
        rows[1][3] = 99
        rows[2][1:4] = [99.5, 99.5, 94]
        result, trades, _ = run_case(
            rows, [1], deposit_usdt=200, offsets=[0, .05], weights=[.5, .5],
            exit='partial', take_profits=[{'offset': .02, 'share': .4},
                                         {'offset': .04, 'share': .6}],
            break_even={'basis': 'average', 'offset': 0}, track_retention=True,
        )
        trade, = trades
        self.assertEqual(trade['filled'], 1)
        self.assertEqual(trade['exit_reason'], 'BREAK_EVEN')
        self.assertEqual(result['break_even_exits'], 1)
        self.assertEqual(trade['exit_price'], 99.5)
        self.assertAlmostEqual(trade['net'], .5)
        self.assertAlmostEqual(trade['peak_net_usdt'], 2.6)
        self.assertAlmostEqual(trade['peak_giveback_usdt'], 2.1)

    def test_full_candle_first_take_can_trigger_break_even_on_same_candle(self):
        close = {'name': 'Candle', 'tf': 1, 'source': 'CLOSE', 'method': 'closed'}
        entry_groups = [[{'left': close, 'operator': 'gt',
                          'right': {'name': 'Constant', 'value': 0}}]]
        for side, take_at_open, calculation in product((1, -1), (False, True),
                                                        ('Full Candle', 'Candle Body', None)):
            with self.subTest(side=side, take_at_open=take_at_open, calculation=calculation):
                take_price = 100 + 2 * side
                opening_price = take_price if take_at_open else 100 - side
                rows = [[i*MINUTE, 100, 100, 100, 100, 1, 100] for i in range(3)]
                rows[1][1:5] = [opening_price, 103, 97, 100 + side]
                config = {
                    'period': {'start_ms': 0, 'end_ms': 3 * MINUTE},
                    'execution': {'allow_entry_on_exit_bar': False},
                    'strategy': {'entry_groups': entry_groups, 'evaluation_schedule': 'union_closes'},
                    'engine': dict(BASE_CONFIG, side=side, exit='partial', maker_fee=.001, taker_fee=.002,
                                   take_profits=[{'offset': .02, 'share': .5}, {'offset': .04, 'share': .5}],
                                   break_even={'basis': 'average', 'offset': 0}),
                    'service_fee_model': {'monthly_cap_usdt': 0, 'positive_gross_share': 0},
                }
                if calculation is not None:
                    if take_at_open:
                        config['comparison_deals'] = {'veles_calculation': calculation}
                    else:
                        config['execution']['veles_calculation'] = calculation
                marks = [row[:5] for row in rows]
                result, trades, _, _ = replay(config, rows, marks, {}, INSTRUMENT, {})
                trade, = trades
                take, protection = trade['exit_fills']
                expected_stop_time = 2 if calculation == 'Full Candle' else 3
                self.assertEqual((take['reason'], take['utc'], take['price'], take['quantity']),
                                 ('TP', iso(2*MINUTE), take_price, .5))
                self.assertEqual((protection['reason'], protection['utc'], protection['price'],
                                  protection['quantity']),
                                 ('BREAK_EVEN', iso(expected_stop_time*MINUTE), 100, .5))
                self.assertAlmostEqual(result['fees'], .2 + .5*take_price*.001 + .5*100*.002)
                self.assertAlmostEqual(trade['net'], .5*take_price*side - .5*100*side - result['fees'])

    def test_full_candle_limit_entry_can_fill_tp1_and_break_even_in_the_same_minute(self):
        rows = bars([100, 100])
        rows[1][1:5] = [100, 106, 94, 100]
        for side, limit, take_price in ((1, 98, 100.94), (-1, 102, 98.94)):
            config = dict(BASE_CONFIG, side=side, deposit_usdt=2*limit, first_order_offset=.02,
                          exit='partial', take_profits=[{'offset': .03, 'share': .5},
                                                      {'offset': .06, 'share': .5}],
                          break_even={'basis': 'average', 'offset': 0})
            for full_candle in (False, True):
                with self.subTest(side=side, full_candle=full_candle):
                    result, trades, _ = simulate(
                        (rows, rows, {}, INSTRUMENT), {MINUTE}, {}, config, 0, 2 * MINUTE,
                        full_candle=full_candle, diagnose_at=2 * MINUTE,
                    )
                    self.assertEqual(result['diagnostic']['limit_entry_check']['outcome'], 'fill')
                    if not full_candle:
                        self.assertEqual(trades, [])
                        self.assertEqual(result['open_position']['quantity'], 2)
                        self.assertEqual(result['open_position']['exit_fills'], [])
                        continue

                    trade, = trades
                    execution_time = iso(2 * MINUTE)
                    self.assertEqual(trade['entry_utc'], execution_time)
                    self.assertEqual(trade['average_entry'], limit)
                    self.assertEqual(trade['quantity'], 2)
                    self.assertEqual([(leg['reason'], leg['utc'], leg['price'], leg['quantity'])
                                      for leg in trade['exit_fills']],
                                     [('TP', execution_time, take_price, 1),
                                      ('BREAK_EVEN', execution_time, limit, 1)])
                    self.assertIsNone(result['open_position'])

    def test_full_candle_short_two_partial_takes_match_veles_same_minute(self):
        cases = (
            ('SOLUSDT 13 Sep', '.01', '.1', ((100.14, .4), (99.64, .4)), (
                (100.05, 100.05, 100.03, 100.05), (100.05, 100.09, 100.04, 100.06),
                (100.23, 100.28, 100.20, 100.27), (100.94, 101.08, 100.93, 100.97),
                (100.68, 100.72, 100.59, 100.59), (100.59, 100.62, 99.48, 100.18),
            )),
            ('SOLUSDT 16 Sep', '.01', '.1', ((97.48, .2), (96.99, .3)), (
                (97.92, 98.05, 97.59, 97.78), (97.78, 98.00, 97.70, 97.82),
                (97.66, 97.81, 97.55, 97.67), (97.67, 97.67, 96.90, 96.98),
            )),
            ('AVAXUSDT 20 Sep', '.001', '.1', ((10.365, 2.3), (10.313, 2.4)), (
                (10.349, 10.411, 10.326, 10.398), (10.398, 10.426, 10.369, 10.391),
                (10.391, 10.405, 10.268, 10.304),
            )),
            ('DOGEUSDT 30 Sep', '.00001', '1', ((.09697, 256), (.09648, 257)), (
                (.09745, .09745, .09712, .09727), (.09727, .09736, .09715, .09717),
                (.09732, .09755, .09732, .09749), (.09754, .09763, .09741, .09742),
                (.09742, .09742, .09644, .09647),
            )),
            ('LINKUSDT 21 Oct', '.001', '.1', ((12.448, 1.9), (12.385, 2)), (
                (12.476, 12.490, 12.476, 12.487), (12.487, 12.507, 12.485, 12.500),
                (12.500, 12.518, 12.500, 12.505), (12.468, 12.468, 12.463, 12.465),
                (12.465, 12.465, 12.378, 12.403),
            )),
        )
        for case, tick, qty_step, expected_fills, candles in cases:
            with self.subTest(case=case):
                # Keep the signal, fills, and candles around the two takes in chronological order.
                rows = [[minute * MINUTE, *ohlc] for minute, ohlc in enumerate(candles)]
                instrument = dict(INSTRUMENT, priceFilter={'tickSize': tick},
                                  lotSizeFilter=dict(INSTRUMENT['lotSizeFilter'], qtyStep=qty_step))
                result, trades, _ = run_case(
                    rows, [1], side=-1, full_candle=True, next_open=True, instrument=instrument,
                    first_order_offset=.002, pull_up=.005, offsets=[0, .01], weights=[.5, .5],
                    stop=.015, stop_basis='last_fill_percent', exit='partial',
                    maker_fee=.0002, taker_fee=.00055,
                    take_profits=[{'offset': .005, 'share': .5}, {'offset': .01, 'share': .5}],
                    break_even={'basis': 'average', 'offset': 0},
                )
                self.assertEqual(len(trades), 1)
                self.assertIsNone(result['open_position'])
                fills = trades[0]['exit_fills']
                self.assertEqual(len(fills), 2)
                for fill, (price, quantity) in zip(fills, expected_fills):
                    self.assertEqual((fill['reason'], fill['price'], fill['utc']),
                                     ('TP', price, iso(len(rows) * MINUTE)))
                    self.assertAlmostEqual(fill['quantity'], quantity)

    def test_full_candle_short_two_partial_takes_require_untouched_break_even(self):
        cases = (
            ('first_take_at_open', 98, 99, 96, ('TP', 'TP')),
            ('break_even_at_opening_take', 98, 100, 96, ('TP', 'BREAK_EVEN')),
            ('break_even_after_intrabar_take', 99, 100, 96, ('TP', 'BREAK_EVEN')),
            ('second_take_one_tick_away', 99, 99, 96.01, ('TP',)),
        )
        for case, opening, high, low, reasons in cases:
            with self.subTest(case=case):
                rows = bars([100, 100, 100])
                rows[2][1:5] = [opening, high, low, 97]
                result, trades, _ = run_case(
                    rows, [1], side=-1, full_candle=True, next_open=True, exit='partial',
                    take_profits=[{'offset': .02, 'share': .5}, {'offset': .04, 'share': .5}],
                    break_even={'basis': 'average', 'offset': 0},
                )
                fills = trades[0]['exit_fills'] if trades else result['open_position']['exit_fills']
                self.assertEqual(tuple(fill['reason'] for fill in fills), reasons)
                self.assertEqual(tuple(fill['utc'] for fill in fills), (iso(3 * MINUTE),) * len(reasons))

    def test_full_candle_short_resting_tp2_conflicts_with_break_even(self):
        # Keep the candles that establish the grid, TP1 and the later conflict.
        link_candles = (
            (11.676, 11.685, 11.669, 11.677),  # 15:59, signal boundary
            (11.677, 11.677, 11.630, 11.634),  # 16:00, orders become active
            (11.690, 11.703, 11.684, 11.687),  # 16:23, first limit
            (11.687, 11.690, 11.679, 11.690),  # 16:24, TP1
            (11.690, 11.701, 11.671, 11.682),  # 16:25, both levels reached
        )
        avax_candles = (
            (8.319, 8.325, 8.317, 8.325),  # 12:29, signal boundary
            (8.325, 8.338, 8.322, 8.327),  # 12:30, orders become active
            (8.327, 8.342, 8.325, 8.342),  # 12:31, first limit
            (8.398, 8.409, 8.397, 8.409),  # 15:06, grid add
            (8.337, 8.341, 8.326, 8.330),  # 16:12, TP1
            (8.366, 8.376, 8.290, 8.319),  # 16:30, exact TP2 touch at 1%
        )
        cases = (
            ('LINKUSDT 11 Sep', link_candles, .0017, .0023, 11.680, 'TP', 11.673, 2.1, 1),
            ('AVAXUSDT 6 Nov', avax_candles, .005, .01, 8.332, 'TP', 8.290, 5.9, 2),
            ('AVAXUSDT with TP2 out of reach', avax_candles, .005, .02,
             8.332, 'BREAK_EVEN', 8.374, 5.9, 2),
        )
        instrument = dict(INSTRUMENT, priceFilter={'tickSize': '.001'},
                          lotSizeFilter=dict(INSTRUMENT['lotSizeFilter'], qtyStep='.1'))
        maker, taker = .0002, .00055
        for case, candles, tp1, tp2, first_price, exit_reason, exit_price, quantity, grid_fills in cases:
            with self.subTest(case=case):
                rows = [[minute * MINUTE, *ohlc] for minute, ohlc in enumerate(candles)]
                result, trades, _ = run_case(
                    rows, [1], side=-1, full_candle=True, next_open=True, instrument=instrument,
                    first_order_offset=.002, pull_up=.005, offsets=[0, .01], weights=[.5, .5],
                    stop=.015, stop_basis='last_fill_percent', exit='partial', maker_fee=maker, taker_fee=taker,
                    take_profits=[{'offset': tp1, 'share': .5}, {'offset': tp2, 'share': .5}],
                    break_even={'basis': 'average', 'offset': 0},
                )
                trade, = trades
                self.assertIsNone(result['open_position'])
                self.assertEqual(trade['filled'], grid_fills)
                first, last = trade['exit_fills']
                self.assertEqual((first['utc'], first['price'], first['reason']),
                                 (iso((len(rows) - 1) * MINUTE), first_price, 'TP'))
                self.assertEqual((last['utc'], last['price'], last['reason']),
                                 (iso(len(rows) * MINUTE), exit_price, exit_reason))
                self.assertAlmostEqual(first['quantity'], quantity)
                self.assertAlmostEqual(last['quantity'], quantity)
                self.assertAlmostEqual(first['fees'], first['notional'] * maker + quantity * first_price * maker)
                exit_fee = maker if exit_reason == 'TP' else taker
                self.assertAlmostEqual(last['fees'], last['notional'] * maker + quantity * exit_price * exit_fee)

    def test_second_take_moves_break_even_to_preceding_take_only_in_that_mode(self):
        rows = bars([100, 102, 104, 103])
        rows[3][3] = 101
        takes = [{'offset': .02, 'share': .3}, {'offset': .04, 'share': .3},
                 {'offset': .06, 'share': .4}]
        result, trades, _ = run_case(rows, [1], exit='partial', take_profits=takes,
                                     break_even={'basis': 'take_profit', 'offset': 0})
        self.assertEqual(result['break_even_exits'], 1)
        self.assertEqual(trades[0]['exit_price'], 102)
        self.assertAlmostEqual(trades[0]['net'], 2.6)
        result, trades, _ = run_case(rows, [1], exit='partial', take_profits=takes,
                                     break_even={'basis': 'average', 'offset': 0})
        self.assertFalse(trades)
        self.assertEqual(result['open_position']['break_even_price'], 100)
        self.assertAlmostEqual(result['open_position']['quantity'], .4)
        self.assertAlmostEqual(result['realized_net'], 1.8)

    def test_short_break_even_adjusts_toward_profit_for_positive_offset(self):
        rows = bars([100, 98, 99.5])
        rows[2][1] = rows[2][3] = 98.5
        result, trades, _ = run_case(
            rows, [1], side=-1, exit='partial',
            take_profits=[{'offset': .02, 'share': .5}, {'offset': .04, 'share': .5}],
            break_even={'basis': 'average', 'offset': .01},
        )
        self.assertEqual(result['break_even_exits'], 1)
        self.assertEqual(trades[0]['exit_price'], 99)
        self.assertAlmostEqual(trades[0]['net'], 1.5)

    def test_full_candle_short_break_even_matches_avax_exact_touch(self):
        # AVAXUSDT SHORT 2013691898, 11 November. The grid fills put the basis between 8.628 and 8.629.
        candles = (
            (8.577, 8.579, 8.571, 8.578),  # 10:59, signal boundary
            (8.578, 8.582, 8.570, 8.581),  # 11:00, orders become active
            (8.579, 8.595, 8.578, 8.591),  # 11:03, first limit
            (8.654, 8.666, 8.654, 8.659),  # 11:15, grid add
            (8.594, 8.597, 8.585, 8.592),  # 11:28, first take
            (8.618, 8.628, 8.616, 8.619),  # 11:43, exact break-even touch
            (8.624, 8.629, 8.619, 8.621),  # 12:51, touches the next tick
        )
        instrument = dict(INSTRUMENT, priceFilter={'tickSize': '.001'},
                          lotSizeFilter=dict(INSTRUMENT['lotSizeFilter'], qtyStep='.1'))
        for high, exit_minute in ((8.628, 6), (8.627, 7)):
            with self.subTest(high=high):
                rows = [[minute * MINUTE, *ohlc] for minute, ohlc in enumerate(candles)]
                rows[5][2] = high
                result, trades, _ = run_case(
                    rows, [1], side=-1, full_candle=True, next_open=True, instrument=instrument,
                    first_order_offset=.002, pull_up=.005, offsets=[0, .01], weights=[.5, .5],
                    stop=.015, stop_basis='last_fill_percent', exit='partial',
                    take_profits=[{'offset': .005, 'share': .5}, {'offset': .01, 'share': .5}],
                    break_even={'basis': 'average', 'offset': 0}, diagnose_at=exit_minute * MINUTE,
                )
                trade, = trades
                first_take, stop = trade['exit_fills']
                self.assertEqual(trade['filled'], 2)
                self.assertEqual(first_take['price'], 8.585)
                self.assertEqual((stop['reason'], stop['price'], stop['utc']),
                                 ('BREAK_EVEN', 8.628, iso(exit_minute * MINUTE)))
                self.assertEqual(result['diagnostic']['exit_check']['break_even_price'], 8.628)
                self.assertAlmostEqual(stop['quantity'], 5.8)

    def test_later_add_without_break_even_updates_remaining_quantity_and_price(self):
        rows = bars([100, 102, 95, 101])
        rows[2][2] = 102
        result, trades, _ = run_case(
            rows, [1], deposit_usdt=200, offsets=[0, .05], weights=[.5, .5],
            exit='partial', take_profits=[{'offset': .02, 'share': .4},
                                          {'offset': .04, 'share': .6}],
        )
        trade, = trades
        self.assertEqual(trade['filled'], 2)
        self.assertEqual(trade['exit_utc'], iso(4*MINUTE))
        self.assertAlmostEqual(trade['exit_fills'][1]['quantity'], 1.65)
        self.assertAlmostEqual(trade['exit_price'], 100.69)
        self.assertAlmostEqual(trade['net'], result['realized_net'])

    def test_partial_fees_and_funding_reconcile_when_position_is_open(self):
        rows = bars([100, 102, 101, 101])
        result, trades, _ = run_case(
            rows, [1], exit='partial', maker_fee=.001, taker_fee=.002,
            funding={2*MINUTE: .01}, take_profits=[{'offset': .02, 'share': .5},
                                                 {'offset': .04, 'share': .5}],
        )
        self.assertFalse(trades)
        self.assertAlmostEqual(result['realized_net'], .849)
        self.assertAlmostEqual(result['funding'], -.505)
        self.assertAlmostEqual(result['fees'], .251)
        self.assertAlmostEqual(result['open_net'], -.206)
        self.assertAlmostEqual(result['total_net'], .643)

    def test_signal_stop_closes_only_remaining_quantity_after_partial_take(self):
        rows = bars([100, 102, 99, 99])
        result, trades, _ = run_case(
            rows, [1], marks=bars([100, 102, 101, 99]), funding={2*MINUTE: .01},
            exit='partial', maker_fee=.001, taker_fee=.002,
            take_profits=[{'offset': .02, 'share': .5}, {'offset': .04, 'share': .5}],
            signal_stop={'offset': None}, stop_events={3*MINUTE},
        )
        trade, = trades
        self.assertEqual(trade['exit_reason'], 'SIGNAL_STOP')
        self.assertEqual([leg['quantity'] for leg in trade['exit_fills']], [.5, .5])
        self.assertAlmostEqual(trade['price_pnl'], .5)
        self.assertAlmostEqual(trade['fees'], .35)
        self.assertAlmostEqual(trade['funding'], -.505)
        self.assertAlmostEqual(trade['net'], -.355)
        self.assertAlmostEqual(result['realized_net'], trade['net'])

    def test_signal_stop_uses_updated_average_before_full_grid_in_both_directions(self):
        for side, prices in ((1, [100, 98, 97, 96]), (-1, [100, 102, 103, 104])):
            with self.subTest(side=side):
                result, trades, _ = run_case(
                    bars(prices), [1], side=side, offsets=[0, .02, .08],
                    weights=[1, 1, 1], deposit_usdt=300, stop=.02,
                    signal_stop={'offset': -.02}, stop_events={2*MINUTE, 4*MINUTE},
                )
                trade, = trades
                self.assertEqual(result['signal_stop_exits'], 1)
                self.assertEqual(trade['exit_reason'], 'SIGNAL_STOP')
                self.assertEqual(trade['exit_utc'], iso(4*MINUTE))
                self.assertEqual(trade['filled'], 2)
                self.assertEqual(trade['exit_price'], prices[-1])

    def test_resting_stop_has_priority_and_positive_signal_offset_checks_profit(self):
        result, trades, _ = run_case(
            bars([100, 94]), [1], stop=.05, signal_stop={'offset': None},
            stop_events={2*MINUTE},
        )
        self.assertEqual(result['signal_stop_exits'], 0)
        self.assertEqual(trades[0]['exit_reason'], 'STOP')
        self.assertEqual(run_case(bars([100, 101, 102]), [1], signal_stop={'offset': .02},
                                  stop_events={2*MINUTE, 3*MINUTE})[1][0]['exit_price'], 102)

    def test_partial_take_under_minimum_is_rejected(self):
        instrument = dict(INSTRUMENT, lotSizeFilter={'qtyStep': '.1', 'minOrderQty': '.1'})
        result, trades, _ = run_case(
            bars([100, 103]), [1], deposit_usdt=10, instrument=instrument,
            exit='partial', take_profits=[{'offset': .02, 'share': .5},
                                          {'offset': .04, 'share': .5}],
        )
        self.assertFalse(trades)
        self.assertEqual(result['rejected_take_levels'], 1)
        self.assertEqual(result['open_position']['quantity'], .1)

    def test_replay_schedules_independent_stop_filter_with_partial_exit(self):
        close = {'name': 'Candle', 'tf': 1, 'source': 'CLOSE', 'method': 'closed'}
        entry = {'left': close, 'operator': 'gt', 'right': {'name': 'Constant', 'value': 99}}
        stop = {'left': close, 'operator': 'lt', 'right': {'name': 'Constant', 'value': 97}}
        clock = [{'mode': 'argument_closes'}]
        rows = [[*row, 1, row[4]] for row in bars([100, 95, 96])]
        strategy = dict(evaluation_schedule='per_group', entry_groups=[[entry]],
                        stop_groups=[[stop]], group_schedules={'entry': clock, 'stop': clock})
        engine = dict(BASE_CONFIG, exit='partial', signal_stop={'offset': None}, stop=.02,
                      offsets=[0, .1], weights=[.5, .5],
                      take_profits=[{'offset': .01, 'share': .5}, {'offset': .02, 'share': .5}])
        del engine['pnl']
        config = dict(period={'start_ms': 0, 'end_ms': len(rows)*MINUTE}, engine=engine,
                      execution={'allow_entry_on_exit_bar': False}, strategy=strategy,
                      service_fee_model={'monthly_cap_usdt': 0, 'positive_gross_share': 0})
        result, trades, _, _ = replay(config, rows, rows, {}, INSTRUMENT, {})
        self.assertEqual(result['signal_stop_exits'], 1)
        self.assertEqual(trades[0]['filled'], 1)
        self.assertEqual(trades[0]['exit_price'], 95)
        self.assertEqual(trades[0]['exit_fills'][0]['reason'], 'SIGNAL_STOP')
        with self.assertRaisesRegex(ValueError, 'supplied together'):
            strategy_schedule(strategy, 'CUSTOM', exit_kind='partial')

    def test_replay_applies_add_and_stop_crossovers_only_with_an_open_position(self):
        for side in (1, -1):
            with self.subTest(side=side):
                prices = [92, 79, 75, 95, 89, 100, 90, 80, 79, 90, 80, 80]
                if side == -1:
                    prices = [200 - price for price in prices]
                rows = [[*row, 1, row[4]] for row in bars(prices)]
                close = {'name': 'Candle', 'tf': 1, 'source': 'CLOSE', 'method': 'closed'}
                favorable = 'cross_up' if side == 1 else 'cross_down'
                adverse = 'cross_down' if side == 1 else 'cross_up'
                levels = (92, 90, 80) if side == 1 else (108, 110, 120)
                groups = {
                    stage + '_groups': [[dict(left=close, operator=operator,
                                              right=dict(name='Constant', value=level))]]
                    for stage, operator, level in zip(
                        ('entry', 'add', 'stop'), (favorable, adverse, adverse), levels,
                    )
                }
                engine = dict(BASE_CONFIG, side=side, mode='SIGNAL', exit='partial',
                              deposit_usdt=200, offsets=[0, .05], weights=[1, 1],
                              signal_stop={'offset': None},
                              take_profits=[{'offset': .5, 'share': 1}])
                config = dict(period=dict(start_ms=0, end_ms=len(rows)*MINUTE), engine=engine,
                              execution=dict(allow_entry_on_exit_bar=False),
                              strategy=dict(evaluation_schedule='union_closes', **groups),
                              service_fee_model=dict(monthly_cap_usdt=0, positive_gross_share=0))
                prepared = PreparedReplay(ClosedSeries(rows, {}), rows, {}, INSTRUMENT)

                idle, _, _, _ = replay_prepared(config, prepared, diagnose_at=2*MINUTE)
                trace = idle['diagnostic']
                for stage in ('add', 'stop'):
                    self.assertTrue(trace['signal_checks'][stage]['groups'][0]['matched'])
                self.assertIsNone(trace['position_before'])
                self.assertIsNone(trace['position_after'])
                self.assertNotIn('signal_add_fill', trace)

                added, trades, _, _ = replay_prepared(config, prepared, diagnose_at=5*MINUTE)
                trace = added['diagnostic']
                self.assertTrue(trace['signal_checks']['add']['groups'][0]['matched'])
                self.assertEqual(trace['signal_add_fill'],
                                 dict(price=89 if side == 1 else 111, quantity=1.12 if side == 1 else .9))
                trade, = trades
                self.assertEqual((trade['entry_utc'], trade['exit_utc']), (iso(4*MINUTE), iso(9*MINUTE)))
                self.assertEqual((trade['filled'], trade['exit_reason'], trade['exit_price']),
                                 (2, 'SIGNAL_STOP', 79 if side == 1 else 121))
                self.assertEqual(added['open_count'], 0)

    def test_invalid_partial_exit_settings_fail_before_simulation(self):
        takes = [{'offset': .02, 'share': .4}, {'offset': .04, 'share': .6}]
        for settings in (
            {'take_profits': [{'offset': .02, 'share': .4}]},
            {'take_profits': list(reversed(takes))},
            {'break_even': {'basis': 'unknown', 'offset': 0}},
            {'signal_stop': {'offset': 0}},
        ):
            with self.subTest(settings=settings), self.assertRaises(ValueError):
                run_case(bars([100]), [1], **(dict(exit='partial', take_profits=takes) | settings))


class ExecutionTests(unittest.TestCase):
    def test_direction_mode_exit_and_market_execution_matrix(self):
        cases = product((1, -1), ('SIMPLE', 'CUSTOM', 'SIGNAL'),
                        ('fixed', 'signal', 'partial'), (False, True))
        for side, mode, exit_kind, next_open in cases:
            with self.subTest(side=side, mode=mode, exit=exit_kind, next_open=next_open):
                adverse, favorable = (80, 120) if side == 1 else (125, 75)
                next_price = favorable - side
                rows = bars([100, adverse, adverse, favorable, next_price, next_price])
                rows[1][1:4] = [100, max(100, adverse), min(100, adverse)]
                rows[3][1:4] = [adverse, max(adverse, favorable), min(adverse, favorable)]
                exit_settings = {}
                if exit_kind == 'partial':
                    exit_settings['take_profits'] = [
                        {'offset': .125, 'share': .5}, {'offset': .25, 'share': .5},
                    ]
                result, trades, _ = run_case(
                    rows, [1], side=side, mode=mode, exit=exit_kind, next_open=next_open,
                    deposit_usdt=1000, offsets=[0, abs(adverse - 100)/100], weights=[1, 1], pnl=.1,
                    add_events={2*MINUTE} if mode == 'SIGNAL' else None,
                    exits={'signal': {4*MINUTE}},
                    **exit_settings,
                )
                trade, = trades
                self.assertEqual(result['open_count'], 0)
                self.assertEqual(trade['entry_utc'], iso(MINUTE))
                self.assertEqual(trade['filled'], 2)
                self.assertAlmostEqual(trade['notional'], 1000)
                self.assertAlmostEqual(trade['quantity'], 5 + 500/adverse)
                self.assertEqual(trade['exit_utc'], iso((5 if exit_kind == 'partial' else 4)*MINUTE))
                self.assertEqual(trade['exit_reason'], 'SIGNAL' if exit_kind == 'signal' else 'TP')
                if exit_kind == 'signal':
                    self.assertEqual(trade['exit_price'], next_price if next_open else favorable)
                elif exit_kind == 'partial':
                    prices = [100, 111.11] if side == 1 else [97.23, 83.34]
                    quantities = [5.62, 5.63] if side == 1 else [4.5, 4.5]
                    self.assertEqual([leg['price'] for leg in trade['exit_fills']], prices)
                    for leg, quantity in zip(trade['exit_fills'], quantities, strict=True):
                        self.assertAlmostEqual(leg['quantity'], quantity)
                else:
                    self.assertEqual(trade['exit_price'], 97.77 if side == 1 else 100)

    def test_stop_waits_for_full_grid_then_wins_over_take_profit(self):
        for side, basis, expected_stop, partial_quantity in (
            (1, 'anchor_additive', 91.00, 2.02),
            (-1, 'last_fill_percent', 109.20, 1.98),
        ):
            with self.subTest(side=side, basis=basis):
                rows = bars([100, 100, 100])
                rows[1][2:4] = [110, 90]
                # The final candle reaches both sides after an inconclusive open.
                rows[2][1:4] = [100-side, 110, 90]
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

    def test_full_candle_market_entry_after_fixed_take_uses_the_next_open(self):
        cases = (
            ('fixed_take_in_previous_candle', 101.1, 100.25, 'fixed', 'TP', 2, 'opened', 2, 0),
            ('fixed_take_at_next_open', 100.8, 101.2, 'fixed', 'TP', 3, 'position_open', 1, 0),
            ('signal_exit_at_next_open', 100.8, 100.25, 'signal', 'SIGNAL', 2, 'same_bar_reentry_blocked', 1, 1),
        )
        for case, high, next_price, mode, reason, exit_minute, outcome, closed, blocked in cases:
            with self.subTest(case=case):
                rows = bars([100, 100.2, 101.6, 101.6])
                rows[1][1:4] = [100, high, 99.9]
                rows[2][1:4] = [next_price, 102, 100.2]
                result, trades, _ = run_case(
                    rows, [1, 2], full_candle=True, next_open=True, exit=mode,
                    pnl=.01 if mode == 'fixed' else None,
                    exits={'signal': {2 * MINUTE}} if mode == 'signal' else None,
                    diagnose_at=2 * MINUTE,
                )
                self.assertEqual(result['diagnostic']['entry_outcome'], outcome)
                self.assertEqual(result['same_bar_reentries_blocked'], blocked)
                self.assertEqual(len(trades), closed)
                self.assertEqual(trades[0]['exit_reason'], reason)
                self.assertEqual(trades[0]['exit_utc'], iso(exit_minute * MINUTE))
                self.assertIsNone(result['open_position'])
                if closed == 2:
                    self.assertEqual(trades[1]['entry_utc'], iso(2 * MINUTE))
                    self.assertEqual(trades[1]['average_entry'], next_price)
                    self.assertEqual(trades[1]['exit_price'], 101.25)

    def test_full_candle_distinguishes_prior_candle_stop_from_stop_at_next_open(self):
        cases = (
            ('stop_in_previous_candle', 95, 96, False, 'STOP', 'opened', 2, 95),
            ('stop_at_next_open', 95.01, 96, False, None, 'position_open', 3, 94.90),
            ('stop_on_previous_close', 95, 95, True, 'STOP', 'same_bar_reentry_blocked', 2, 95),
        )
        for case, low, close, stop_close, exit_at_signal, outcome, stop_minute, stop_price in cases:
            with self.subTest(case=case):
                rows = bars([100, 96, 95.6])
                rows[1][1:5] = [100, 100, low, close]
                rows[2][1:4] = [94.90, 96, 94.8]
                result, trades, _ = run_case(
                    rows, [1, 2], full_candle=True, next_open=True, stop=.05,
                    stop_close=stop_close, diagnose_at=2 * MINUTE,
                )
                self.assertEqual(result['diagnostic']['exit_check']['exit_reason'], exit_at_signal)
                self.assertEqual(result['diagnostic']['entry_outcome'], outcome)
                trade, = trades
                self.assertEqual(trade['exit_reason'], 'STOP')
                self.assertEqual(trade['exit_utc'], iso(stop_minute * MINUTE))
                self.assertEqual(trade['exit_price'], stop_price)
                if outcome == 'opened':
                    self.assertEqual(result['open_position']['entry_utc'], iso(2 * MINUTE))
                    self.assertAlmostEqual(result['open_position']['average_entry'], 94.90)
                else:
                    self.assertIsNone(result['open_position'])

    def test_full_candle_short_limit_reentry_distinguishes_stop_candles(self):
        cases = (
            # SOLUSDT SHORT 2013692002, 1 October. TP1 arms the break-even stop.
            ('SOLUSDT', '3', 'BREAK_EVEN', 118.88, 119.13, 118.306, (
                (118.51, 118.67, 118.49, 118.65), (118.65, 119.13, 118.56, 118.89),
                (118.40, 118.44, 118.25, 118.29), (118.81, 118.92, 118.80, 118.90),
                (118.90, 118.95, 118.87, 118.91), (118.75, 118.76, 118.67, 118.73),
                (118.73, 118.73, 118.21, 118.23),
            )),
            # LTCUSDT SHORT 2013692250, 17 September. The second grid fill sets the stop.
            ('LTCUSDT', '2', 'STOP', 53.69, 53.78, 53.42, (
                (52.35, 52.42, 52.35, 52.38), (52.38, 52.43, 52.37, 52.42),
                (52.43, 52.48, 52.43, 52.48), (52.89, 52.93, 52.86, 52.91),
                (53.65, 53.69, 53.62, 53.68), (53.68, 53.70, 53.56, 53.57),
                (53.51, 53.51, 53.44, 53.44), (53.44, 53.48, 53.40, 53.40),
            )),
        )
        for symbol, price_scale, reason, stop_price, limit, pull_up_price, candles in cases:
            instrument = dict(INSTRUMENT, priceScale=price_scale,
                              lotSizeFilter=dict(INSTRUMENT['lotSizeFilter'], qtyStep='.1'))
            config = dict(side=-1, full_candle=True, next_open=True, first_order_offset=.002,
                          pull_up=.005, offsets=[0, .01], weights=[.5, .5], stop=.015,
                          exit='partial', stop_basis='last_fill_percent',
                          take_profits=[{'offset': .005, 'share': .5}, {'offset': .01, 'share': .5}],
                          break_even={'basis': 'average', 'offset': 0}, instrument=instrument)
            timings = ['previous_candle', 'next_open']
            if reason == 'BREAK_EVEN':
                timings.append('take_and_break_even_in_previous_candle')
            for timing in timings:
                with self.subTest(symbol=symbol, timing=timing):
                    # Keep the candles that affect execution and place the second signal on the exit boundary.
                    rows = [[minute * MINUTE, *ohlc] for minute, ohlc in enumerate(candles)]
                    signal = len(rows) - 3
                    previous = rows[signal - 1]
                    if timing == 'next_open':
                        previous[2] = round(stop_price - .01, 2)
                        previous[4] = min(previous[4], previous[2])
                        rows[signal][1] = stop_price
                    elif timing == 'take_and_break_even_in_previous_candle':
                        rows[signal - 2][3:5] = [118.40, 118.40]
                        previous[3] = 118.25

                    result, trades, _ = run_case(rows, [1, signal], diagnose_at=signal * MINUTE, **config)
                    diagnostic = result['diagnostic']
                    trade, = trades
                    self.assertEqual((trade['exit_reason'], trade['exit_price']), (reason, stop_price))
                    self.assertEqual(result['raw_entry_signals'], 2)
                    if timing == 'next_open':
                        self.assertEqual(trade['exit_utc'], iso((signal + 1) * MINUTE))
                        self.assertEqual(diagnostic['entry_outcome'], 'position_open')
                        self.assertIsNone(diagnostic['pending_entry_after'])
                        self.assertEqual(result['pull_up_cancellations'], 0)
                        continue

                    self.assertEqual(trade['exit_utc'], iso(signal * MINUTE))
                    self.assertEqual(diagnostic['entry_outcome'], 'limit_entry_submitted')
                    self.assertIsNone(diagnostic['position_after'])
                    self.assertEqual(diagnostic['pending_entry_after']['limit_price'], limit)
                    self.assertEqual(diagnostic['pending_entry_after']['pull_up_price'], pull_up_price)
                    self.assertEqual(result['pull_up_cancellations'], 1)

                    cancelled, _, _ = run_case(rows, [1, signal], diagnose_at=len(rows) * MINUTE, **config)
                    diagnostic = cancelled['diagnostic']
                    self.assertEqual(diagnostic['limit_entry_check']['outcome'], 'pull_up')
                    self.assertEqual(diagnostic['pending_entry_before']['signal_utc'], iso(signal * MINUTE))
                    self.assertIsNone(diagnostic['pending_entry_after'])
                    self.assertIsNone(cancelled['open_position'])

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

    def test_signal_add_cannot_retroactively_trigger_the_new_stop(self):
        rows = bars([100, 95, 97, 89])
        rows[1][1:4] = [99, 100, 88]
        rows[3][1:4] = [97, 98, 89]

        result, trades, _ = run_case(
            rows, [1], mode='SIGNAL', offsets=[0, .02], weights=[1, 1],
            stop=.05, add_events={2 * MINUTE}, diagnose_at=2 * MINUTE,
        )

        diagnostic = result['diagnostic']
        self.assertEqual(diagnostic['signal_add_fill']['price'], 95)
        self.assertFalse(diagnostic['exit_check']['stop_hit'])
        self.assertEqual(diagnostic['position_after']['filled'], 2)
        self.assertEqual(trades[0]['exit_reason'], 'STOP')
        self.assertEqual(trades[0]['exit_price'], 90.25)
        self.assertEqual(trades[0]['exit_utc'], iso(4 * MINUTE))

    def test_signal_mode_ordinary_stop_uses_last_next_open_fill(self):
        for side, stop_price in ((1, 89.90), (-1, 110.48)):
            with self.subTest(side=side):
                rows = bars([100, 100-5*side, 100-7*side, 100-9*side])
                rows[1][1:4] = [100, max(100, rows[1][4]), min(100, rows[1][4])]
                first_add_open = 100-5.2*side
                rows[2][1:4] = [first_add_open, max(first_add_open, rows[2][4]),
                               min(first_add_open, rows[2][4])]
                final_open = 100-7.79*side
                edge = stop_price-.1*side
                rows[3][1:4] = [final_open, max(final_open, rows[3][4], edge),
                               min(final_open, rows[3][4], edge)]
                result, trades, _ = run_case(
                    rows, [1], side=side, mode='SIGNAL', deposit_usdt=300,
                    offsets=[0, .02, .04], weights=[1, 1, 1], stop=.025,
                    stop_basis='anchor_additive', next_open=True,
                    add_events={2*MINUTE, 3*MINUTE}, diagnose_at=3*MINUTE,
                )
                trade, = trades
                self.assertIsNone(result['diagnostic']['exit_check']['stop_price'])
                self.assertAlmostEqual(result['diagnostic']['signal_add_fill']['price'], final_open)
                self.assertEqual((trade['filled'], trade['exit_reason']), (3, 'STOP'))
                self.assertAlmostEqual(trade['exit_price'], stop_price)

    def test_signal_add_uses_next_open_when_configured(self):
        rows = bars([100, 100, 97])
        rows[1][3:5] = [93, 95]

        result, _, _ = run_case(
            rows, [1], mode='SIGNAL', offsets=[0, .02], weights=[1, 1],
            next_open=True, add_events={2 * MINUTE}, diagnose_at=2 * MINUTE,
        )

        self.assertEqual(result['diagnostic']['signal_add_fill']['price'], 97)
        self.assertEqual(result['open_position']['filled'], 2)

    def test_resting_take_executes_before_a_signal_add_at_the_same_close(self):
        rows = bars([100, 95])
        rows[1][1:4] = [99, 106, 94]

        result, trades, _ = run_case(
            rows, [1], mode='SIGNAL', offsets=[0, .02], weights=[1, 1],
            pnl=.05, add_events={2 * MINUTE}, diagnose_at=2 * MINUTE,
        )

        self.assertEqual(result['diagnostic']['exit_check']['adds_in_minute'], 0)
        self.assertEqual(trades[0]['filled'], 1)
        self.assertEqual(trades[0]['exit_price'], 105)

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

    def test_first_limit_sizes_order_before_rounding_price(self):
        instrument = dict(INSTRUMENT, priceFilter={'tickSize': '.0001'},
                          lotSizeFilter=dict(INSTRUMENT['lotSizeFilter'], qtyStep='.1'))
        rows = bars([1.3087, 1.3087])
        rows[1][2] = 1.3283
        result, _, _ = run_case(
            rows, [1], instrument=instrument, side=-1, limit_rounding='floor',
            deposit_usdt=30.55155, first_order_offset=.015,
        )
        position = result['open_position']
        self.assertAlmostEqual(position['quantity'], 22.9)
        self.assertAlmostEqual(position['average_entry'], 1.3283)

    def test_full_candle_custom_limit_grid_prices_from_signal_reference(self):
        instrument = dict(INSTRUMENT, priceFilter={'tickSize': '.001'},
                          lotSizeFilter=dict(INSTRUMENT['lotSizeFilter'], qtyStep='.1'))
        # AVAXUSDT SHORT #2013690189. Four unfilled adds are priced from the same reference.
        cases = (
            (7.262, 7.276, 7.334, 6.8, 6.8),
            (7.172, 7.186, 7.243, 6.9, 6.9),
            (7.230, 7.244, 7.302, 6.9, 6.8),
            (7.152, 7.166, 7.223, 6.9, 6.9),
            (7.294, 7.308, 7.366, 6.8, 6.7),
            (7.048, 7.062, 7.118, 7.0, 7.0),
            (7.083, 7.097, 7.153, 7.0, 6.9),
            (7.111, 7.125, 7.182, 7.0, 6.9),
            (7.130, 7.144, 7.201, 6.9, 6.9),
        )
        for reference, first_price, add_price, first_qty, add_qty in cases:
            with self.subTest(reference=reference):
                rows = bars([reference] * 3)
                rows[1][2] = first_price
                rows[2][2] = add_price
                result, _, _ = run_case(
                    rows, [1], instrument=instrument, full_candle=True, next_open=True,
                    side=-1, first_order_offset=.002, offsets=[0, .01], weights=[.5, .5],
                    diagnose_at=2 * MINUTE,
                )
                first = result['diagnostic']['position_after']
                self.assertEqual(first['entry_utc'], iso(2 * MINUTE))
                self.assertEqual(first['filled'], 1)
                self.assertAlmostEqual(first['average_entry'], first_price)
                self.assertAlmostEqual(first['quantity'], first_qty)
                self.assertEqual(first['next_order_price'], add_price)
                position = result['open_position']
                self.assertEqual(position['filled'], 2)
                self.assertAlmostEqual(position['quantity'], first_qty + add_qty)
                self.assertAlmostEqual(position['average_entry'],
                                       (first_price * first_qty + add_price * add_qty) / (first_qty + add_qty))

    def test_full_candle_custom_limit_grid_sizes_both_orders_before_rounding_price(self):
        instrument = dict(INSTRUMENT, priceFilter={'tickSize': '.001'},
                          lotSizeFilter=dict(INSTRUMENT['lotSizeFilter'], qtyStep='.1'))
        rows = bars([7.130] * 3)
        rows[1][2] = 7.144
        rows[2][2] = 7.201
        # With these allocations the rounded prices would size both orders at 7.0 AVAX.
        result, _, _ = run_case(
            rows, [1], instrument=instrument, full_candle=True, next_open=True,
            side=-1, first_order_offset=.002, offsets=[0, .01],
            deposit_usdt=100.417, weights=[50.009, 50.408], diagnose_at=2 * MINUTE,
        )
        self.assertAlmostEqual(result['diagnostic']['position_after']['quantity'], 6.9)
        self.assertEqual(result['open_position']['filled'], 2)
        self.assertAlmostEqual(result['open_position']['quantity'], 13.8)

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

    def test_first_limit_and_pull_up_follow_open_or_intrabar_priority(self):
        for side in (1, -1):
            for opening, priority, outcome, ambiguous in (
                (100, 'fill', 'fill', 1),
                (100, 'pull_up', 'pull_up', 1),
                (100 - side * 6, 'pull_up', 'fill', 0),
                (100 + side * 4, 'fill', 'pull_up', 0),
            ):
                with self.subTest(side=side, opening=opening, priority=priority):
                    rows = bars([100, 100])
                    rows[1][1:4] = [opening, 106, 94]
                    result, _, _ = run_case(
                        rows, [1], side=side, first_order_offset=0.05, pull_up=0.03,
                        limit_entry_priority=priority, maker_fee=.001, diagnose_at=2 * MINUTE,
                    )
                    self.assertEqual(result['ambiguous_limit_entries'], ambiguous)
                    self.assertEqual(result['open_count'], int(outcome == 'fill'))
                    self.assertEqual(result['pull_up_cancellations'], int(outcome == 'pull_up'))
                    self.assertEqual(result['diagnostic']['limit_entry_check'],
                                     dict(outcome=outcome, ambiguous=bool(ambiguous)))
                    if outcome == 'pull_up':
                        self.assertEqual(result['fees'], 0)
                        self.assertIsNone(result['pending_entry'])

    def test_full_candle_pull_up_uses_close_while_limit_is_pending(self):
        for side in (1, -1):
            for opening_move, closing_move, cancelled in (
                (0, 0, False), (4, 0, False), (0, 3, True), (0, 4, True),
            ):
                with self.subTest(side=side, opening_move=opening_move, closing_move=closing_move):
                    limit = 100 - 5 * side
                    low, high = sorted((100, 100 + 5 * side))
                    rows = bars([100, 100, 100])
                    rows[1][1:5] = [100 + opening_move * side, high, low, 100 + closing_move * side]
                    low, high = sorted((100, limit))
                    rows[2][2:5] = [high, low, limit]
                    result, trades, _ = run_case(
                        rows, [1], side=side, first_order_offset=.05, pull_up=.03,
                        full_candle=True, diagnose_at=2 * MINUTE,
                    )
                    diagnostic = result['diagnostic']
                    self.assertEqual(diagnostic['limit_entry_check'],
                                     dict(outcome='pull_up' if cancelled else 'waiting', ambiguous=False))
                    self.assertEqual(result['pull_up_cancellations'], int(cancelled))
                    self.assertEqual(trades, [])
                    if cancelled:
                        self.assertIsNone(diagnostic['pending_entry_after'])
                        self.assertIsNone(result['open_position'])
                    else:
                        self.assertEqual(diagnostic['pending_entry_after'], diagnostic['pending_entry_before'])
                        self.assertAlmostEqual(result['open_position']['average_entry'], limit)
                        self.assertEqual(result['open_position']['entry_utc'], iso(3 * MINUTE))

    def test_full_candle_short_custom_rounds_pull_up_to_next_tick(self):
        cases = (
            ('2026-09-29', (68.34, 68.34, 68.22, 68.22),
             (68.08, 68.11, 67.97, 68.01), (68.01, 68.04, 67.99, 68.00),
             (68.38, 68.52, 68.38, 68.50), 68.00, 68.47),
            ('2026-12-01', (43.37, 43.37, 43.32, 43.32),
             (43.17, 43.17, 43.16, 43.17), (43.19, 43.19, 43.15, 43.16),
             (43.42, 43.45, 43.42, 43.45), 43.16, 43.45),
        )
        for date, first, wick, cancellation, later_entry, threshold, limit in cases:
            for touches_limit in (False, True):
                with self.subTest(date=date, touches_limit=touches_limit):
                    # Keep only the signal boundary and the relevant historical candles.
                    rows = bars([first[0]])
                    rows.extend([i * MINUTE, *prices] for i, prices in
                                enumerate((first, wick, cancellation, later_entry), start=1))
                    if touches_limit:
                        rows[3][2] = limit
                    result, _, _ = run_case(
                        rows, [1], side=-1, next_open=True, full_candle=True,
                        first_order_offset=.002, pull_up=.005, diagnose_at=4 * MINUTE,
                        offsets=[0, .01], weights=[.5, .5],
                    )
                    diagnostic = result['diagnostic']
                    pending = diagnostic['pending_entry_before']
                    self.assertEqual(pending['pull_up_price'], threshold)
                    self.assertEqual(pending['limit_price'], limit)
                    self.assertIsNone(diagnostic['pending_entry_after'])
                    expected = 'fill' if touches_limit else 'pull_up'
                    self.assertEqual(diagnostic['limit_entry_check']['outcome'], expected)
                    self.assertEqual(result['pull_up_cancellations'], int(not touches_limit))
                    if touches_limit:
                        self.assertEqual(result['open_position']['average_entry'], limit)
                    else:
                        self.assertIsNone(result['open_position'])

    def test_full_candle_short_custom_pull_up_uses_instrument_price_scale(self):
        cases = (
            ('2013692002 2026-10-05', .005, (120.99, 121, 120.87, 120.97),
             (120.40, 120.43, 120.33, 120.39), (120.39, 120.39, 120.24, 120.26),
             120.386, 121.23),
            ('2013692002 2026-10-12', .005, (112.11, 112.22, 112.11, 112.19),
             (111.57, 111.61, 111.56, 111.56), (111.56, 111.57, 111.55, 111.55),
             111.550, 112.33),
            ('2013692002 2026-10-23', .005, (104.56, 104.66, 104.56, 104.66),
             (104.12, 104.14, 104.03, 104.04), (104.04, 104.09, 104.03, 104.03),
             104.038, 104.76),
            ('2013692002 2026-11-29', .005, (72.54, 72.65, 72.45, 72.46),
             (72.21, 72.26, 72.18, 72.18), (72.20, 72.20, 72.13, 72.15),
             72.178, 72.68),
            ('2013799841 2026-11-23', .001, (70.76, 70.78, 70.70, 70.70),
             (70.70, 70.74, 70.69, 70.71), (70.71, 70.73, 70.68, 70.69),
             70.690, 70.90),
        )
        # The exchange price scale also applies when the tick is serialized without trailing zeros.
        instrument = dict(INSTRUMENT, priceScale='3')
        for case, pull_up, first, before, cancellation, threshold, limit in cases:
            with self.subTest(case=case):
                # Keep the opening candle, a prior threshold probe, and the Veles cancellation candle.
                rows = bars([first[0]])
                rows.extend([minute * MINUTE, *prices] for minute, prices in
                            enumerate((first, before, cancellation), start=1))
                result, trades, _ = run_case(
                    rows, [1], side=-1, next_open=True, full_candle=True, instrument=instrument,
                    first_order_offset=.002, pull_up=pull_up, diagnose_at=4 * MINUTE,
                    offsets=[0, .01], weights=[.5, .5],
                )
                diagnostic = result['diagnostic']
                pending = diagnostic['pending_entry_before']
                self.assertIsNotNone(pending)
                self.assertEqual(pending['pull_up_price'], threshold)
                self.assertEqual(pending['limit_price'], limit)
                self.assertEqual(diagnostic['limit_entry_check'], dict(outcome='pull_up', ambiguous=False))
                self.assertEqual(result['pull_up_cancellations'], 1)
                self.assertIsNone(diagnostic['pending_entry_after'])
                self.assertIsNone(result['open_position'])
                self.assertEqual(trades, [])

    def test_full_candle_fills_limit_before_pull_up_at_close(self):
        entry = {
            'left': {'name': 'Candle', 'tf': 1, 'source': 'CLOSE', 'method': 'closed'},
            'operator': 'gt',
            'right': {'name': 'Constant', 'value': 99},
        }
        for side, opens_at_pull_up in product((1, -1), (False, True)):
            with self.subTest(side=side, opens_at_pull_up=opens_at_pull_up):
                limit, pull_up = 100 - 5 * side, 100 + 3 * side
                low, high = sorted((limit, pull_up))
                opening = pull_up if opens_at_pull_up else 100
                rows = [[0, 100, 100, 100, 100, 1, 100],
                        [MINUTE, opening, high, low, pull_up, 1, pull_up]]
                config = {
                    'period': {'start_ms': 0, 'end_ms': 2 * MINUTE},
                    'execution': {'allow_entry_on_exit_bar': False, 'veles_calculation': 'Full Candle'},
                    'strategy': {'evaluation_schedule': 'union_closes', 'entry_groups': [[entry]],
                                 'exit_groups': [[entry]]},
                    'engine': dict(BASE_CONFIG, side=side, first_order_offset=.05, pull_up=.03,
                                   limit_entry_priority='pull_up'),
                    'service_fee_model': {'monthly_cap_usdt': 0, 'positive_gross_share': 0},
                }
                prepared = PreparedReplay(ClosedSeries(rows, {}), [row[:5] for row in rows], {}, INSTRUMENT)
                result, _, _, _ = replay_prepared(config, prepared, diagnose_at=2 * MINUTE)
                self.assertEqual(result['diagnostic']['limit_entry_check'],
                                 dict(outcome='fill', ambiguous=False))
                self.assertEqual(result['pull_up_cancellations'], 0)
                self.assertAlmostEqual(result['open_position']['average_entry'], limit)
                self.assertEqual(result['open_position']['entry_utc'], iso(2 * MINUTE))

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

    def test_full_candle_enters_at_start_of_both_may_2026_veles_windows(self):
        history_start = int(datetime(2026, 5, 23, 7, 25, tzinfo=timezone.utc).timestamp()) * 1000
        closes = [84.07, 84.06, 84.06, 84.06, 84.06, 84.02, 83.91, 83.95, 83.92, 83.96,
                  83.97, 84.03, 83.99, 83.94, 83.96, 83.84, 83.85, 83.80, 83.82, 83.83, 83.73]
        # Earlier minutes contribute only closes to Bollinger Bands. The four
        # traded minutes preserve the Bybit OHLC used in both Veles runs.
        ohlc = [(price,) * 4 for price in closes] + [
            (83.73, 83.74, 82.61, 82.88), (82.88, 83.04, 82.79, 82.82),
            (82.82, 83.04, 82.71, 83.02), (83.02, 83.04, 82.10, 82.42),
        ]
        rows = [[history_start + index * MINUTE, o, h, l, c, 1, c]
                for index, (o, h, l, c) in enumerate(ohlc)]
        instrument = dict(INSTRUMENT, lotSizeFilter={'qtyStep': '.1', 'minOrderQty': '.1',
                                                     'minNotionalValue': '5'})
        prepared = PreparedReplay(ClosedSeries(rows, {}), [row[:5] for row in rows], {}, instrument)
        entry = {
            'left': {'name': 'Candle', 'tf': 1, 'source': 'CLOSE', 'method': 'closed'},
            'operator': 'lt',
            'right': {'name': 'Bollinger Bands (Lower)', 'tf': 1, 'method': 'closed', 'period': 20, 'k': 2},
        }
        first_window_open = rows[len(closes)][0]
        end = rows[-1][0] + MINUTE
        cases = [('2013681691', first_window_open, first_window_open, 83.73, 1.7, 83.56, 83.85, 0),
                 ('2013681860', first_window_open + MINUTE, first_window_open + 2*MINUTE,
                  82.88, 1.8, 82.71, 83, 1)]
        for veles_id, start, add_at, entry_price, qty, add_price, target, closed in cases:
            with self.subTest(veles_id=veles_id):
                config = {
                    'period': {'start_ms': start, 'end_ms': end},
                    'execution': {'allow_entry_on_exit_bar': False, 'veles_calculation': 'Full Candle'},
                    'engine': dict(BASE_CONFIG, next_open=True, deposit_usdt=300, pnl=.0025,
                                   weights=[.5, .5], offsets=[0, .002], maker_fee=.0002, taker_fee=.00055),
                    'strategy': {'evaluation_schedule': 'union_closes', 'entry_groups': [[entry]],
                                 'exit_groups': [[entry]]},
                    'service_fee_model': {'monthly_cap_usdt': 0, 'positive_gross_share': 0},
                }
                result, trades, _, signals = replay_prepared(config, prepared, diagnose_at=add_at + MINUTE)

                self.assertEqual(result['start'], iso(start))
                self.assertIn(start, signals)
                before_add = result['diagnostic']['position_before']
                self.assertEqual(before_add['entry_utc'], iso(start))
                self.assertAlmostEqual(before_add['average_entry'], entry_price)
                self.assertAlmostEqual(before_add['quantity'], qty)
                self.assertEqual(before_add['next_order_price'], add_price)
                check = result['diagnostic']['exit_check']
                self.assertEqual(check['adds_in_minute'], 1)
                self.assertAlmostEqual(check['position_after_adds']['quantity'], 2 * qty)
                self.assertEqual(check['fixed_tp_price'], target)
                self.assertEqual((result['closed'], result['open_count']), (closed, 1 - closed))
                if closed:
                    trade, = trades
                    self.assertEqual((trade['exit_reason'], trade['exit_price'], trade['exit_utc']),
                                     ('TP', target, iso(end)))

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
