"""Regression coverage for targeted Veles divergence diagnostics."""

import csv
import json
import subprocess
import sys
from contextlib import redirect_stdout
from decimal import Decimal
from io import StringIO
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

from simulator.compare import compare_deals
from simulator.indicators import MINUTE, iso
from simulator.run import PreparedReplay, digest, replay_prepared, run, write_rows
from simulator.signals import ClosedSeries


HEADER = 'entry_msk,exit_msk,reason,net_usdt,grid\n'
FILL_HEADER = HEADER.rstrip('\n') + ',entry_fill_msk\n'


def close_below(price):
    return {
        'left': {'name': 'Candle', 'tf': 1, 'source': 'CLOSE', 'method': 'closed'},
        'operator': 'lt',
        'right': {'name': 'Constant', 'value': price},
    }


class DealComparisonTests(unittest.TestCase):
    def test_minute_close_mpu_is_compared_separately_on_stop_candle(self):
        instrument = {
            'priceFilter': {'tickSize': '.01'},
            'lotSizeFilter': {'qtyStep': '.01', 'minOrderQty': '.01'},
        }
        config = {
            'schema_version': 1,
            'period': {'start_ms': MINUTE, 'end_ms': 3 * MINUTE},
            'execution': {'allow_entry_on_exit_bar': False},
            'engine': dict(deposit_usdt=100, leverage=1, maker_fee=.001, taker_fee=.002,
                           offsets=[0], weights=[1], mode='CUSTOM',
                           exit='fixed', pnl=.5, stop=.02, slippage=0, reinvest=0),
            'strategy': dict(evaluation_schedule='union_closes',
                             entry_groups=[[close_below(101)]], exit_groups=[[close_below(0)]]),
            'service_fee_model': {'monthly_cap_usdt': 0, 'positive_gross_share': 0},
            'market': {'symbol': 'FIXTUREUSDT'},
        }
        with TemporaryDirectory() as directory:
            root = Path(directory)
            reference = root / 'reference.json'
            reference.write_text(json.dumps({
                'url': 'https://example.invalid/backtests/fixture',
                'platform_results': dict(header_net_usdt=-2.30, closed_trades=1,
                                         stop_exits=1, mpu_usdt=-7.99),
            }), encoding='utf-8')
            config['reference'] = dict(path=reference.name, sha256=digest(reference))
            path = root / 'config.json'
            for side, close, stop in ((1, 92, 98), (-1, 108, 102)):
                with self.subTest(side=side):
                    config['engine']['side'] = side
                    path.write_text(json.dumps(config), encoding='utf-8')
                    rows = [[i * MINUTE, 100, 100, 100, 100, 1, 100] for i in range(3)]
                    rows[-1][1:5] = [100, 110, 90, close]
                    marks = [[i * MINUTE, 100, 100, 100, 100] for i in range(3)]
                    with (
                        patch('simulator.run.load_data', return_value=(rows, marks, {}, instrument, {}, {})),
                        redirect_stdout(StringIO()),
                    ):
                        report = run(path, root / 'output')

                    result, = report['results']
                    self.assertEqual(result['mpu'], 2)
                    self.assertEqual(result['minute_close_mpu_usdt'], 8)
                    self.assertEqual(report['comparison']['minute_close_mpu'],
                                     dict(local_usdt=8, veles_usdt=7.99, delta_usdt=.01))
                    self.assertEqual(result['stop_exits'], 1)
                    with (root / 'output/configured-trades.csv').open(newline='', encoding='utf-8') as stream:
                        trade, = csv.DictReader(stream)
                    self.assertEqual(float(trade['exit_price']), stop)

    def test_veles_mpu_rounding_on_both_sides_of_a_cent_for_any_market(self):
        instrument = {
            'priceFilter': {'tickSize': '.01'},
            'lotSizeFilter': {'qtyStep': '.1', 'minOrderQty': '.1'},
        }
        cases = (
            (121.59, 4.3, 118.19, None, '14.620', '522.837', 14.61),
            (116.50, 4.5, 113.64, None, '12.870', '524.250', 12.87),
            (121.59, 4.3, 118.19, 'half_up', '14.620', '522.837', 14.62),
        )
        with TemporaryDirectory() as directory:
            root = Path(directory)
            reference = root / 'reference.json'
            path = root / 'config.json'
            for entry, qty, close, mode, raw, cost, expected in cases:
                with self.subTest(entry=entry, close=close, mode=mode):
                    reference.write_text(json.dumps({
                        'url': 'https://example.invalid/backtests/fixture',
                        'platform_results': dict(header_net_usdt=0, closed_trades=1,
                                                 stop_exits=1, mpu_usdt=-expected),
                    }), encoding='utf-8')
                    spec = dict(path=reference.name, sha256=digest(reference))
                    if mode:
                        spec['mpu_rounding'] = mode
                    config = {
                        'schema_version': 1,
                        'period': {'start_ms': MINUTE, 'end_ms': 3 * MINUTE},
                        'execution': {'allow_entry_on_exit_bar': False, 'veles_calculation': 'Full Candle'},
                        'engine': dict(deposit_usdt=entry * (qty + .01), leverage=1, maker_fee=0, taker_fee=0,
                                       offsets=[0], weights=[1], mode='CUSTOM', side=1,
                                       exit='fixed', pnl=.5, stop=.025, slippage=0, reinvest=0, next_open=True),
                        'strategy': dict(evaluation_schedule='union_closes',
                                         entry_groups=[[close_below(125)]], exit_groups=[[close_below(0)]]),
                        'service_fee_model': {'monthly_cap_usdt': 0, 'positive_gross_share': 0},
                        'market': {'symbol': 'FIXTUREUSDT'},
                        'reference': spec,
                    }
                    path.write_text(json.dumps(config), encoding='utf-8')
                    rows = [[i * MINUTE, entry, entry, entry, entry, 1, entry] for i in range(3)]
                    rows[2][3:5] = [close - 1, close]
                    with (
                        patch('simulator.run.load_data', return_value=(rows, rows, {}, instrument, {}, {})),
                        redirect_stdout(StringIO()),
                    ):
                        report = run(path, root / 'output')

                    result, = report['results']
                    basis = result['minute_close_mpu_basis']
                    self.assertEqual(Decimal(basis['loss_usdt']), Decimal(raw))
                    self.assertEqual(Decimal(basis['position_notional_usdt']), Decimal(cost))
                    self.assertEqual(result['stop_exits'], 1)
                    self.assertEqual(report['comparison']['mpu_rounding'], mode or 'truncate')
                    self.assertEqual(report['comparison']['minute_close_mpu'],
                                     dict(local_usdt=expected, veles_usdt=expected, delta_usdt=0))

    def test_veles_mpu_matches_solusdt_2013686512_with_two_fills_and_take_at_open(self):
        start = 1793319540000  # 2026-10-30 03:19 MSK
        candle_prices = [
            (93.39, 94.40, 93.39, 94.23),
            (94.23, 94.32, 93.70, 94.20),
            (94.20, 94.31, 92.88, 92.95),
        ]
        rows = [[start + i * MINUTE, *ohlc, 10, 1000] for i, ohlc in enumerate(candle_prices)]
        instrument = {
            'priceFilter': {'tickSize': '.01'},
            'lotSizeFilter': {'qtyStep': '.1', 'minOrderQty': '.1'},
        }
        config = {
            'schema_version': 1,
            'period': {'start_ms': start, 'end_ms': start + 3 * MINUTE},
            'execution': {'allow_entry_on_exit_bar': False, 'veles_calculation': 'Full Candle'},
            'engine': dict(deposit_usdt=200, leverage=1, maker_fee=.0002, taker_fee=.00055,
                           offsets=[0, .005], weights=[.5, .5], mode='CUSTOM', side=1,
                           exit='fixed', pnl=.002, stop=.009, stop_basis='last_fill_percent',
                           slippage=0, reinvest=0, next_open=True),
            'strategy': dict(evaluation_schedule='union_closes',
                             entry_groups=[[close_below(94.24)]], exit_groups=[[close_below(0)]]),
            'service_fee_model': {'monthly_cap_usdt': 0, 'positive_gross_share': 0},
            'market': {'symbol': 'SOLUSDT'},
        }
        with TemporaryDirectory() as directory:
            root = Path(directory)
            reference = root / 'reference.json'
            reference.write_text(json.dumps({
                'url': 'https://veles.finance/cabinet/backtests/2013686512',
                'platform_results': dict(header_net_usdt=.25, closed_trades=1,
                                         stop_exits=0, mpu_usdt=-2.07),
            }), encoding='utf-8')
            config['reference'] = dict(path=reference.name, sha256=digest(reference))
            path = root / 'config.json'
            path.write_text(json.dumps(config), encoding='utf-8')
            with (
                patch('simulator.run.load_data', return_value=(rows, rows, {}, instrument, {}, {})),
                redirect_stdout(StringIO()),
            ):
                report = run(path, root / 'output')
            with (root / 'output/configured-trades.csv').open(newline='', encoding='utf-8') as stream:
                trade, = csv.DictReader(stream)

        self.assertEqual((trade['filled'], float(trade['quantity'])), ('2', 2))
        self.assertAlmostEqual(float(trade['average_entry']), 93.99)
        self.assertEqual((trade['exit_reason'], float(trade['exit_price'])), ('TP', 94.17))
        result, = report['results']
        self.assertAlmostEqual(result['minute_close_mpu_usdt'], 2.08)
        self.assertEqual(report['comparison']['minute_close_mpu'],
                         dict(local_usdt=2.07, veles_usdt=2.07, delta_usdt=0))

    def test_veles_mpu_uses_full_short_position_on_break_even_and_preserves_earlier_peak(self):
        start = 1795958940000  # 2026-11-29 16:29 MSK
        instrument = {
            'priceFilter': {'tickSize': '.01'},
            'lotSizeFilter': {'qtyStep': '.1', 'minOrderQty': '.1'},
            'priceScale': 2,
        }
        config = {
            'schema_version': 1,
            'period': {'start_ms': start, 'end_ms': start + 6 * MINUTE},
            'execution': {'allow_entry_on_exit_bar': False, 'veles_calculation': 'Full Candle'},
            'engine': dict(deposit_usdt=100, leverage=1, maker_fee=.0002, taker_fee=.00055,
                           offsets=[0, .01], weights=[.5, .5], mode='CUSTOM', side=-1,
                           exit='partial', stop=.015, stop_basis='last_fill_percent',
                           first_order_offset=.002, pull_up=.005, slippage=0, reinvest=0, next_open=True,
                           take_profits=[{'offset': .005, 'share': .5}, {'offset': .01, 'share': .5}],
                           break_even={'basis': 'average', 'offset': 0}),
            'strategy': dict(evaluation_schedule='union_closes', entry_groups=[[close_below(71.71)]]),
            'service_fee_model': {'monthly_cap_usdt': 0, 'positive_gross_share': 0},
            'market': {'symbol': 'SOLUSDT'},
        }
        cases = (
            ('SOLUSDT observed close', (71.76, 71.98, 71.74, 71.75), '.270', .27, .027),
            ('larger earlier loss', (71.76, 72.38, 71.74, 72.38), '.324', .32, .324),
        )
        with TemporaryDirectory() as directory:
            root = Path(directory)
            reference = root / 'reference.json'
            path = root / 'config.json'
            for case, earlier, raw_loss, displayed, minute_close_mpu in cases:
                with self.subTest(case=case):
                    # Keep the entry, first take and break-even candles from the historical trade.
                    candles = (
                        (71.55, 71.70, 71.53, 71.70), (71.70, 71.99, 71.69, 71.76), earlier,
                        (71.54, 71.54, 71.43, 71.44), (71.60, 71.72, 71.60, 71.70),
                        (71.70, 72.29, 71.69, 72.29),
                    )
                    rows = [[start + i * MINUTE, *ohlc, 10, 700] for i, ohlc in enumerate(candles)]
                    reference.write_text(json.dumps({
                        'url': 'https://veles.finance/cabinet/backtests/2013692002',
                        'platform_results': dict(header_net_usdt=.08, closed_trades=1,
                                                 stop_exits=1, mpu_usdt=-displayed),
                    }), encoding='utf-8')
                    config['reference'] = dict(path=reference.name, sha256=digest(reference))
                    path.write_text(json.dumps(config), encoding='utf-8')
                    with (
                        patch('simulator.run.load_data', return_value=(rows, rows, {}, instrument, {}, {})),
                        redirect_stdout(StringIO()),
                    ):
                        report = run(path, root / 'output')
                    result, = report['results']
                    basis = result['minute_close_mpu_basis']
                    self.assertEqual(Decimal(basis['loss_usdt']), Decimal(raw_loss))
                    self.assertEqual(Decimal(basis['position_notional_usdt']), Decimal('43.104'))
                    self.assertAlmostEqual(result['minute_close_mpu_usdt'], minute_close_mpu)
                    self.assertEqual((result['partial_tp_fills'], result['break_even_exits']), (1, 1))
                    self.assertEqual(report['comparison']['minute_close_mpu'],
                                     dict(local_usdt=displayed, veles_usdt=displayed, delta_usdt=0))

    def test_header_net_deducts_open_deal_fees_separately_from_closed_net(self):
        rows = [[i * MINUTE, price, price, price, price, 1, price]
                for i, price in enumerate((100, 100, 102, 100, 101))]
        instrument = {
            'priceFilter': {'tickSize': '.01'},
            'lotSizeFilter': {'qtyStep': '.01', 'minOrderQty': '.01'},
        }
        config = {
            'schema_version': 1,
            'execution': {'allow_entry_on_exit_bar': False},
            'engine': dict(deposit_usdt=100, leverage=1, maker_fee=.001, taker_fee=.0025,
                           offsets=[0], weights=[1], mode='CUSTOM', side=1,
                           exit='fixed', pnl=.02, stop=None, slippage=0, reinvest=0),
            'strategy': dict(evaluation_schedule='union_closes',
                             entry_groups=[[close_below(101.5)]], exit_groups=[[close_below(0)]]),
            'service_fee_model': {'monthly_cap_usdt': 0, 'positive_gross_share': 0},
            'market': {'symbol': 'FIXTUREUSDT'},
        }
        with TemporaryDirectory() as directory:
            root = Path(directory)
            journal = root / 'deals.csv'
            journal.write_text(HEADER + '01.01.1970 03:02,01.01.1970 03:03,TP,1.65,1/1\n',
                               encoding='utf-8')
            config['comparison_deals'] = dict(path=journal.name, sha256=digest(journal))
            for end, open_fee, header_net in ((3, 0, 1.65), (5, .25, 1.40)):
                with self.subTest(open_fee=open_fee):
                    config['period'] = dict(start_ms=MINUTE, end_ms=end * MINUTE)
                    reference = root / 'reference.json'
                    reference.write_text(json.dumps({
                        'url': 'https://example.invalid/backtests/fixture',
                        'platform_results': dict(header_net_usdt=header_net, closed_trades=1, stop_exits=0),
                    }), encoding='utf-8')
                    config['reference'] = dict(path=reference.name, sha256=digest(reference))
                    path = root / 'config.json'
                    path.write_text(json.dumps(config), encoding='utf-8')
                    with (
                        patch('simulator.run.load_data', return_value=(rows, rows, {}, instrument, {}, {})),
                        redirect_stdout(StringIO()),
                    ):
                        report = run(path, root / 'output')

                    result, = report['results']
                    self.assertAlmostEqual(result['platform_closed_net'], 1.648)
                    self.assertAlmostEqual(result['open_deal_fees_usdt'], open_fee)
                    self.assertAlmostEqual(result['platform_header_net'], 1.648 - open_fee)
                    self.assertEqual(report['comparison']['header_net'],
                                     dict(local_usdt=header_net, veles_usdt=header_net, delta_usdt=0))
                    self.assertEqual(report['comparison']['deals']['displayed_platform_net_sum'], 1.65)

    def test_header_net_rounding_applies_after_summing_both_signs(self):
        instrument = {
            'priceFilter': {'tickSize': '.01'},
            'lotSizeFilter': {'qtyStep': '.01', 'minOrderQty': '.01'},
        }
        cases = ((102, None, .0025, 3.296, 3.29, 3.30),
                 (98, .02, .00252, -4.99792, -4.99, -5.00))
        with TemporaryDirectory() as directory:
            root = Path(directory)
            for exit_price, stop, taker_fee, raw_net, truncated, nearest in cases:
                rows = [[i * MINUTE, price, price, price, price, 1, price]
                        for i, price in enumerate((100, 100, exit_price, 100, exit_price))]
                config = {
                    'schema_version': 1,
                    'period': {'start_ms': MINUTE, 'end_ms': len(rows) * MINUTE},
                    'execution': {'allow_entry_on_exit_bar': False},
                    'engine': dict(deposit_usdt=100, leverage=1, maker_fee=.001, taker_fee=taker_fee,
                                   offsets=[0], weights=[1], mode='CUSTOM', side=1,
                                   exit='fixed', pnl=.02, stop=stop, slippage=0, reinvest=0),
                    'strategy': dict(evaluation_schedule='union_closes',
                                     entry_groups=[[close_below(101.5)]], exit_groups=[[close_below(0)]]),
                    'service_fee_model': {'monthly_cap_usdt': 0, 'positive_gross_share': 0},
                    'market': {'symbol': 'FIXTUREUSDT'},
                }
                for mode, expected in (('truncate', truncated), ('half_up', nearest)):
                    with self.subTest(raw_net=raw_net, mode=mode):
                        reference = root / 'reference.json'
                        reference.write_text(json.dumps({
                            'url': 'https://example.invalid/backtests/fixture',
                            'platform_results': dict(header_net_usdt=expected, closed_trades=2,
                                                     stop_exits=2 if stop is not None else 0),
                        }), encoding='utf-8')
                        config['reference'] = dict(path=reference.name, sha256=digest(reference),
                                                   header_net_rounding=mode)
                        path = root / 'config.json'
                        path.write_text(json.dumps(config), encoding='utf-8')
                        with (
                            patch('simulator.run.load_data', return_value=(rows, rows, {}, instrument, {}, {})),
                            redirect_stdout(StringIO()),
                        ):
                            report = run(path, root / 'output')

                        result, = report['results']
                        self.assertEqual(result['closed'], 2)
                        self.assertAlmostEqual(result['platform_header_net'], raw_net)
                        self.assertEqual(report['comparison']['header_net'],
                                         dict(local_usdt=expected, veles_usdt=expected, delta_usdt=0))
                        self.assertEqual(report['comparison']['header_net_rounding'], mode)

    def test_header_net_and_mpu_rounding_use_the_journal_independently_of_drawdown(self):
        instrument = {
            'priceFilter': {'tickSize': '.001'},
            'lotSizeFilter': {'qtyStep': '.01', 'minOrderQty': '.01'},
        }
        rows = [[0, 100, 100, 100, 100, 1, 100],
                [MINUTE, 100, 100, 100, 100, 1, 100],
                [2 * MINUTE, 100, 100, 97.994, 97.994, 1, 97.994]]
        config = {
            'schema_version': 1,
            'period': {'start_ms': MINUTE, 'end_ms': 3 * MINUTE},
            'execution': {'allow_entry_on_exit_bar': False},
            'engine': dict(deposit_usdt=100, leverage=1, maker_fee=.001, taker_fee=.002505,
                           offsets=[0], weights=[1], mode='CUSTOM', side=1,
                           exit='fixed', pnl=.5, stop=.02, slippage=0, reinvest=0),
            'strategy': dict(evaluation_schedule='union_closes',
                             entry_groups=[[close_below(101)]], exit_groups=[[close_below(0)]]),
            'service_fee_model': {'monthly_cap_usdt': 0, 'positive_gross_share': 0},
            'market': {'symbol': 'FIXTUREUSDT'},
        }
        cases = (
            ('default half-up', '-2.50', {}, 'half_up', 'half_up', -2.50, 2.01, 'confirmed'),
            ('explicit auto with truncate', '-2.49', {'header_net_rounding': 'auto', 'mpu_rounding': 'auto'},
             'truncate', 'truncate', -2.49, 2.00, 'confirmed'),
            ('manual drawdown', '-2.50', {'closed_balance_rounding': 'truncate'},
             'half_up', 'half_up', -2.50, 2.01, 'confirmed'),
            ('manual aggregate modes', '-2.49', {'header_net_rounding': 'half_up', 'mpu_rounding': 'half_up'},
             'half_up', 'half_up', -2.50, 2.01, 'confirmed'),
            ('equivalent journal modes', '-2.00', {}, 'half_up', 'truncate', -2.00, 2.00, 'equivalent'),
            ('unconfirmed journal', '-2.51', {}, 'half_up', 'truncate', -2.50, 2.00, 'unconfirmed'),
            ('missing journal', None, {}, 'half_up', 'truncate', -2.50, 2.00, 'no_comparable_net'),
        )
        with TemporaryDirectory() as directory:
            root = Path(directory)
            path = root / 'config.json'
            journal = root / 'deals.csv'
            reference = root / 'reference.json'
            reference.write_text(json.dumps({
                'url': 'https://example.invalid/backtests/fixture',
                'platform_results': dict(header_net_usdt=-2.49, closed_trades=1, stop_exits=1, mpu_usdt=-2.00),
            }), encoding='utf-8')
            for case, journal_net, settings, header_mode, mpu_mode, header_net, mpu, status in cases:
                with self.subTest(case=case):
                    config['engine']['taker_fee'] = 0 if status == 'equivalent' else .002505
                    config['reference'] = dict(path=reference.name, sha256=digest(reference), **settings)
                    if journal_net is None:
                        config.pop('comparison_deals', None)
                    else:
                        journal.write_text(HEADER + f'01.01.1970 03:02,01.01.1970 03:03,STOP,{journal_net},1/1\n',
                                           encoding='utf-8')
                        config['comparison_deals'] = dict(path=journal.name, sha256=digest(journal))
                    path.write_text(json.dumps(config), encoding='utf-8')
                    with (
                        patch('simulator.run.load_data', return_value=(rows, rows, {}, instrument, {}, {})),
                        redirect_stdout(StringIO()),
                    ):
                        comparison = run(path, root / 'output')['comparison']

                    self.assertEqual(comparison['header_net']['local_usdt'], header_net)
                    self.assertEqual(comparison['minute_close_mpu']['local_usdt'], mpu)
                    for field, mode in (('header_net_rounding', header_mode), ('mpu_rounding', mpu_mode)):
                        selection = comparison[f'{field}_selection']
                        requested = settings.get(field, 'auto')
                        self.assertEqual(comparison[field], mode)
                        self.assertEqual(selection['requested'], requested)
                        self.assertEqual(selection['selected'], mode)
                        self.assertEqual(selection['status'], status if requested == 'auto' else 'manual')
                        self.assertEqual(selection['compared_closed_deals'], int(journal_net is not None))
                        self.assertEqual(selection['matches'], {'half_up': int(journal_net in ('-2.00', '-2.50')),
                                                               'truncate': int(journal_net in ('-2.00', '-2.49'))})
                    if 'closed_balance_rounding' in settings:
                        self.assertEqual(comparison['closed_balance_rounding'], 'truncate')

    def test_veles_stop_matches_local_stop_subtypes_and_preserves_other_differences(self):
        cases = (
            ('STOP', 'STOP', 0, 1, 'STOP', []),
            ('STOP', 'SIGNAL_STOP', 0, 1, 'STOP', []),
            ('STOP', 'BREAK_EVEN', 0, 1, 'STOP', []),
            ('STOP', 'BREAK_EVEN', 1, 1, 'STOP', ['exit']),
            ('STOP', 'SIGNAL_STOP', 0, 2, 'STOP', ['filled']),
            ('STOP', 'TP', 0, 1, 'TP', ['reason']),
            ('STOP', 'SIGNAL', 0, 1, 'SIGNAL', ['reason']),
            ('BREAK_EVEN', 'SIGNAL_STOP', 0, 1, 'SIGNAL_STOP', ['reason']),
            ('SIGNAL_STOP', 'STOP', 0, 1, 'STOP', ['reason']),
        )
        with TemporaryDirectory() as directory:
            journal = Path(directory) / 'deals.csv'
            for platform, local, delay, filled, normalized, fields in cases:
                with self.subTest(platform=platform, local=local, delay=delay, filled=filled):
                    journal.write_text(
                        HEADER + f'01.01.2025 03:00,01.01.2025 03:05,{platform},-1.00,1/2\n',
                        encoding='utf-8',
                    )
                    trades = [dict(entry_utc='2025-01-01T00:00:00+00:00',
                                   exit_utc=f'2025-01-01T00:{5 + delay:02d}:00+00:00',
                                   exit_reason=local, filled=filled, net=-1, funding=0)]
                    report = compare_deals(journal, trades)
                    row, = report['rows']
                    self.assertEqual((row['platform_reason'], row['local_reason']), (platform, local))
                    self.assertEqual(row['local_reason_normalized'], normalized)
                    self.assertEqual(report['matching_raw_exit_reasons'], int(platform == local))
                    self.assertEqual(report['matching_exit_reasons'], int(platform == normalized))
                    self.assertEqual(report['matching_exit_times'], int(delay == 0))
                    self.assertEqual(report['matching_grid_fills'], int(filled == 1))
                    if fields:
                        first = report['first_difference']
                        self.assertEqual(first['fields'], fields)
                        self.assertEqual(first['veles']['exit_reason'], platform)
                        self.assertEqual(first['local']['exit_reason'], local)
                        self.assertEqual(first['local'].get('normalized_exit_reason', local), normalized)
                    else:
                        self.assertIsNone(report['first_difference'])

    def test_full_candle_fixed_and_partial_take_profits_use_candle_boundary(self):
        original = '2025-01-01T23:59:00+03:00'
        boundary = '2025-01-02T00:00:00+03:00'
        for calculation, exit_kind, reason, expected in (
            ('Full Candle', 'fixed', 'TP', boundary),
            (None, 'fixed', 'TP', original),
            ('Tick', 'fixed', 'TP', original),
            ('Tick', 'partial', 'TP', original),
            ('Full Candle', None, 'TP', original),
            ('Full Candle', 'partial', 'TP', boundary),
            ('Full Candle', 'fixed', 'STOP', original),
            ('Full Candle', 'fixed', 'SIGNAL_STOP', original),
            ('Full Candle', 'partial', 'STOP', original),
            ('Full Candle', 'signal', 'SIGNAL', original),
        ):
            with self.subTest(calculation=calculation, exit_kind=exit_kind, reason=reason):
                local = [dict(entry_utc='2025-01-01T20:55:00+00:00',
                              exit_utc=boundary, exit_reason=reason, filled=1, net=1, funding=0)]
                with TemporaryDirectory() as directory:
                    platform = Path(directory) / 'deals.csv'
                    platform.write_text(HEADER + f'01.01.2025 23:55,01.01.2025 23:59,{reason},1,1/1\n',
                                        encoding='utf-8')
                    result = compare_deals(platform, local, veles_calculation=calculation, exit_kind=exit_kind)
                row, = result['rows']
                offset = 60 if expected == boundary else 0
                self.assertEqual(row['platform_exit'], original)
                self.assertEqual(row['platform_exit_normalized'], expected)
                self.assertEqual(row['platform_exit_adjustment_seconds'], offset)
                self.assertEqual(row['local_exit'], boundary)
                self.assertEqual(row['exit_seconds_delta'], 60 - offset)
                self.assertEqual(result['matching_exit_times'], int(offset == 60))
                if offset:
                    self.assertIsNone(result['first_difference'])
                else:
                    self.assertEqual(result['first_difference']['fields'], ['exit'])

    def test_full_candle_report_keeps_original_time_and_traces_a_real_delay(self):
        instrument = {
            'priceFilter': {'tickSize': '.01'},
            'lotSizeFilter': {'qtyStep': '.01', 'minOrderQty': '.01'},
        }
        config = {
            'schema_version': 1,
            'execution': {'allow_entry_on_exit_bar': False},
            'engine': dict(deposit_usdt=100, leverage=1, maker_fee=0, taker_fee=0,
                           offsets=[0], weights=[1], mode='CUSTOM', side=1,
                           exit='fixed', pnl=.02, stop=None, slippage=0, reinvest=0),
            'strategy': dict(evaluation_schedule='union_closes', entry_groups=[[close_below(101)]]),
            'service_fee_model': {'monthly_cap_usdt': 0, 'positive_gross_share': 0},
            'market': {'symbol': 'FIXTUREUSDT'},
        }
        cases = (('fixed', 0), ('fixed', 1), ('partial', 0), ('partial', 1))
        with TemporaryDirectory() as directory:
            root = Path(directory)
            for exit_kind, delay in cases:
                with self.subTest(exit_kind=exit_kind, delay=delay):
                    prices = [100, 100, 100, 101] + [100] * delay + [102]
                    rows = [[i * MINUTE, 100, price, 100, price, 1, price] for i, price in enumerate(prices)]
                    config['period'] = {'start_ms': MINUTE, 'end_ms': len(rows) * MINUTE}
                    config['engine']['exit'] = exit_kind
                    config['strategy']['exit_groups'] = [[close_below(0)]] if exit_kind == 'fixed' else []
                    net = '2'
                    if exit_kind == 'partial':
                        config['engine']['take_profits'] = [{'offset': .01, 'share': .5},
                                                           {'offset': .02, 'share': .5}]
                        net = '1.5'
                    platform = root / 'deals.csv'
                    platform.write_text(HEADER + f'01.01.1970 03:02,01.01.1970 03:04,TP,{net},1/1\n',
                                        encoding='utf-8')
                    config['comparison_deals'] = dict(path=platform.name, sha256=digest(platform),
                                                      veles_calculation='Full Candle')
                    config_path = root / 'config.json'
                    config_path.write_text(json.dumps(config), encoding='utf-8')
                    output = root / 'output'
                    with (
                        patch('simulator.run.load_data', return_value=(rows, rows, {}, instrument, {}, {})),
                        redirect_stdout(StringIO()),
                    ):
                        run(config_path, output)
                    result = json.loads((output / 'results.json').read_text(encoding='utf-8'))
                    comparison = result['comparison']['deals']
                    row, = comparison['rows']
                    local_exit = iso((5 + delay) * MINUTE)
                    self.assertEqual(comparison['matching_exit_times'], int(delay == 0))
                    self.assertEqual(row['platform_exit'], '1970-01-01T03:04:00+03:00')
                    self.assertEqual(row['platform_exit_normalized'], '1970-01-01T03:05:00+03:00')
                    self.assertEqual(row['platform_exit_adjustment_seconds'], 60)
                    self.assertEqual(row['local_exit'], local_exit)
                    self.assertEqual(row['exit_seconds_delta'], delay * 60)
                    with (output / 'configured-trades.csv').open(newline='', encoding='utf-8') as stream:
                        trade, = csv.DictReader(stream)
                    self.assertEqual(trade['exit_utc'], local_exit)
                    self.assertEqual(trade['exit_reason'], 'TP')
                    if exit_kind == 'partial':
                        self.assertEqual(result['results'][0]['partial_tp_fills'], 1)
                    first = comparison['first_difference']
                    if not delay:
                        self.assertIsNone(first)
                    else:
                        self.assertEqual(first['fields'], ['exit'])
                        self.assertEqual(first['veles']['exit_utc'], '1970-01-01T00:04:00+00:00')
                        self.assertEqual(first['veles']['normalized_exit_utc'], '1970-01-01T00:05:00+00:00')
                        self.assertEqual(first['local']['exit_utc'], local_exit)
                        self.assertEqual(first['at_utc'], '1970-01-01T00:05:00+00:00')
                        self.assertEqual(first['local_trace_status'], 'captured')
                        self.assertEqual(first['local_trace']['high'], 100)

    def test_cli_pairs_full_candle_limit_using_first_fill_and_keeps_raw_times(self):
        rows = [[i * MINUTE, price, price, price, price, 1, price]
                for i, price in enumerate((100, 99, 94, 105))]
        instrument = {'priceFilter': {'tickSize': '.01'},
                      'lotSizeFilter': {'qtyStep': '.01', 'minOrderQty': '.01'}}
        config = {
            'schema_version': 1, 'market': {'symbol': 'FIXTUREUSDT'},
            'period': {'start_ms': 0, 'end_ms': 4 * MINUTE},
            'execution': {'allow_entry_on_exit_bar': False, 'veles_calculation': 'Full Candle'},
            'engine': dict(deposit_usdt=100, leverage=1, maker_fee=0, taker_fee=0,
                           mode='CUSTOM', side=1, offsets=[0], weights=[1], exit='fixed',
                           first_order_offset=.05, pnl=.02, stop=None, slippage=0, reinvest=0),
            'strategy': dict(evaluation_schedule='union_closes',
                             entry_groups=[[close_below(101)]], exit_groups=[[close_below(0)]]),
            'service_fee_model': {'monthly_cap_usdt': 0, 'positive_gross_share': 0},
        }
        with TemporaryDirectory() as directory:
            root = Path(directory)
            platform = root / 'deals.csv'
            platform.write_text(FILL_HEADER + '01.01.1970 03:01,01.01.1970 03:03,TP,—,1/1,01.01.1970 03:02\n',
                                encoding='utf-8')
            config['comparison_deals'] = dict(path=platform.name, sha256=digest(platform))
            config_path = root / 'config.json'
            config_path.write_text(json.dumps(config), encoding='utf-8')
            with (patch('simulator.run.load_data', return_value=(rows, rows, {}, instrument, {}, {})),
                  redirect_stdout(StringIO())):
                report = run(config_path, root / 'out')
            with (root / 'out/configured-trades.csv').open(newline='', encoding='utf-8') as handle:
                trade, = csv.DictReader(handle)

        deals = report['comparison']['deals']
        row, = deals['rows']
        self.assertEqual((deals['matching_entries'], deals['matching_exit_times']), (1, 1))
        self.assertIsNone(deals['first_difference'])
        self.assertEqual(row['platform_entry'], '1970-01-01T03:01:00+03:00')
        self.assertEqual(row['platform_entry_fill'], '1970-01-01T03:02:00+03:00')
        self.assertEqual(row['platform_entry_normalized'], '1970-01-01T03:03:00+03:00')
        self.assertEqual(row['local_entry'], '1970-01-01T00:03:00+00:00')
        self.assertEqual(row['local_entry'], trade['entry_utc'])
        self.assertIsNone(row['platform_net_rounded'])
        self.assertIsNone(deals['displayed_platform_net_sum'])
        self.assertIsNone(deals['closed_balance_drawdown_ui_delta_usdt'])

    def test_limit_pairing_reports_missing_fill_and_detects_a_minute_difference(self):
        local = [dict(entry_utc='2026-04-26T21:55:00+00:00', exit_utc='2026-04-26T21:55:00+00:00',
                      exit_reason='BREAK_EVEN', filled=1, net=.01, funding=0)]
        with TemporaryDirectory() as directory:
            platform = Path(directory) / 'deals.csv'
            deal = '27.04.2026 00:55,27.04.2026 00:55,BREAK_EVEN,.01,1/1,'
            for fill in ('', '27.04.2026 00:53'):
                with self.subTest(fill=fill):
                    platform.write_text(FILL_HEADER + deal + fill + '\n', encoding='utf-8')
                    result = compare_deals(platform, local, veles_calculation='Full Candle', limit_entry=True)
                    self.assertEqual(result['matching_entries'], 0)
                    if not fill:
                        self.assertIsNone(result['first_difference'])
                        self.assertEqual(result['platform_entries_without_fill'], ['2026-04-27T00:55:00+03:00'])
                        self.assertEqual(result['local_entries_unverified'], ['2026-04-26T21:55:00+00:00'])
                        self.assertEqual(result['only_local_entries'], [])
                    else:
                        first = result['first_difference']
                        self.assertEqual(first['kind'], 'entry')
                        self.assertEqual(first['at_utc'], '2026-04-26T21:54:00+00:00')
                        self.assertEqual(first['veles']['entry_utc'], '2026-04-26T21:55:00+00:00')
                        self.assertEqual(first['veles']['entry_fill_utc'], '2026-04-26T21:53:00+00:00')
                        self.assertEqual(first['veles']['normalized_entry_utc'], first['at_utc'])
                        self.assertEqual(result['only_local_entries'], ['2026-04-26T21:55:00+00:00'])

    def test_drawdown_compares_full_precision_with_truncated_closed_net(self):
        def deal(entry, exit_, net, funding):
            return dict(entry_utc=f'2025-01-01T00:{entry}:00+00:00',
                        exit_utc=f'2025-01-01T00:{exit_}:00+00:00',
                        exit_reason='SIGNAL', filled=1, net=net, funding=funding)

        local = [deal('10', '15', -1.259, .01), deal('00', '05', 1.239, .01),
                 deal('05', '10', -2.017, .01)]
        with TemporaryDirectory() as directory:
            platform = Path(directory) / 'deals.csv'
            platform.write_text(HEADER +
                                '01.01.2025 03:10,01.01.2025 03:15,SIGNAL,-1.26,1/1\n' +
                                '01.01.2025 03:00,01.01.2025 03:05,SIGNAL,1.22,1/1\n' +
                                '01.01.2025 03:05,01.01.2025 03:10,SIGNAL,-2.02,1/1\n',
                                encoding='utf-8')
            result = compare_deals(platform, local)

        self.assertEqual(result['platform_closed_balance_drawdown_ui_usdt'], 3.28)
        self.assertEqual(result['local_closed_balance'], dict(closed_balance_drawdown_usdt=3.296,
                              closed_balance_drawdown_ui_usdt=3.28, closed_net_ui_usdt=-2.06))
        self.assertEqual(result['closed_balance_drawdown_ui_delta_usdt'], 0)

    def test_drawdown_rounding_is_applied_per_deal_in_the_replay_and_veles_report(self):
        prices = (100, 100, 102, 100, 98, 100, 98)
        rows = [[i * MINUTE, price, price, price, price, 1, price]
                for i, price in enumerate(prices)]
        instrument = {
            'priceFilter': {'tickSize': '.01'},
            'lotSizeFilter': {'qtyStep': '.01', 'minOrderQty': '.01'},
        }
        config = {
            'schema_version': 1,
            'period': {'start_ms': MINUTE, 'end_ms': len(rows) * MINUTE},
            'execution': {'allow_entry_on_exit_bar': False},
            'engine': dict(deposit_usdt=100, leverage=1, maker_fee=.001, taker_fee=.002505,
                           offsets=[0], weights=[1], mode='CUSTOM', side=1,
                           exit='fixed', pnl=.02, stop=.02, slippage=0, reinvest=0),
            'strategy': dict(evaluation_schedule='union_closes',
                             entry_groups=[[close_below(101.5)]], exit_groups=[[close_below(0)]]),
            'service_fee_model': {'monthly_cap_usdt': 0, 'positive_gross_share': 0},
            'market': {'symbol': 'FIXTUREUSDT'},
        }
        with TemporaryDirectory() as directory:
            root = Path(directory)
            journal = root / 'deals.csv'
            journal.write_text(
                HEADER + '01.01.1970 03:02,01.01.1970 03:03,TP,1.65,1/1\n'
                '01.01.1970 03:04,01.01.1970 03:05,STOP,-2.50,1/1\n'
                '01.01.1970 03:06,01.01.1970 03:07,STOP,-2.50,1/1\n', encoding='utf-8',
            )
            config['comparison_deals'] = dict(path=journal.name, sha256=digest(journal))
            reference = root / 'reference.json'
            reference.write_text(json.dumps({
                'url': 'https://example.invalid/backtests/fixture',
                'platform_results': dict(header_net_usdt=-3.34, closed_trades=3, stop_exits=2),
            }), encoding='utf-8')
            path = root / 'config.json'
            cases = (({}, 'auto', 'half_up', 5.00, -3.35, 0),
                     ({'closed_balance_rounding': 'half_up'}, 'half_up', 'half_up', 5.00, -3.35, 0),
                     ({'closed_balance_rounding': 'truncate'}, 'truncate', 'truncate', 4.98, -3.34, -.02))
            for settings, requested, mode, drawdown, net_ui, delta in cases:
                with self.subTest(requested=requested):
                    config['reference'] = dict(path=reference.name, sha256=digest(reference), **settings)
                    path.write_text(json.dumps(config), encoding='utf-8')
                    with (
                        patch('simulator.run.load_data', return_value=(rows, rows, {}, instrument, {}, {})),
                        redirect_stdout(StringIO()),
                    ):
                        report = run(path, root / 'output')

                    result, = report['results']
                    comparison = report['comparison']
                    deals = comparison['deals']
                    self.assertAlmostEqual(result['closed_balance_drawdown_usdt'], 4.99198)
                    self.assertEqual(result['closed_balance_drawdown_ui_usdt'], drawdown)
                    self.assertEqual(result['closed_net_ui_usdt'], net_ui)
                    self.assertEqual(comparison['header_net']['delta_usdt'], 0)
                    self.assertEqual(comparison['closed_balance_rounding'], mode)
                    self.assertEqual(comparison['closed_balance_rounding_selection'],
                                     dict(requested=requested, selected=mode,
                                          status='confirmed' if requested == 'auto' else 'manual',
                                          compared_closed_deals=3, matches={'truncate': 0, 'half_up': 3}))
                    self.assertEqual(comparison['local'][0]['closed_balance_drawdown_ui_usdt'], drawdown)
                    self.assertEqual(deals['local_closed_balance']['closed_balance_drawdown_ui_usdt'], drawdown)
                    self.assertEqual(deals['platform_closed_balance_drawdown_ui_usdt'], 5)
                    self.assertEqual(deals['closed_balance_drawdown_ui_delta_usdt'], delta)

            config.pop('comparison_deals')
            config['reference']['closed_balance_rounding'] = 'auto'
            path.write_text(json.dumps(config), encoding='utf-8')
            with (
                patch('simulator.run.load_data', return_value=(rows, rows, {}, instrument, {}, {})),
                redirect_stdout(StringIO()),
            ):
                report = run(path, root / 'output')
            self.assertEqual(report['results'][0]['closed_balance_drawdown_ui_usdt'], 4.98)
            self.assertEqual(report['comparison']['closed_balance_rounding_selection'],
                             dict(requested='auto', selected='truncate', status='no_comparable_net',
                                  compared_closed_deals=0, matches={'truncate': 0, 'half_up': 0}))

            config['reference']['closed_balance_rounding'] = 'down'
            path.write_text(json.dumps(config), encoding='utf-8')
            with self.assertRaisesRegex(ValueError, r'reference\.closed_balance_rounding'):
                run(path, root / 'output')

    def test_auto_drawdown_rounding_uses_only_comparable_deals_with_numeric_net(self):
        def trade(entry, exit_, net, *, reason='STOP', filled=1):
            return dict(entry_utc=f'2025-01-01T00:{entry:02d}:00+00:00',
                        exit_utc=f'2025-01-01T00:{exit_:02d}:00+00:00',
                        exit_reason=reason, filled=filled, net=net, funding=0)

        cases = (
            ((1.236, -2.496), ('1.24', '-2.50'), 'half_up', 'confirmed', (0, 2)),
            ((1.236, -2.496), ('1.23', '-2.49'), 'truncate', 'confirmed', (2, 0)),
            ((1.234, -2.494), ('1.23', '-2.49'), 'truncate', 'equivalent', (2, 2)),
            ((1.236, -2.496), ('1.24', '-2.51'), 'truncate', 'unconfirmed', (0, 1)),
            ((1.236, -2.496), ('-', ''), 'truncate', 'no_comparable_net', (0, 0)),
        )
        with TemporaryDirectory() as directory:
            journal = Path(directory) / 'deals.csv'
            for (gain, loss), (net_a, net_b), mode, status, (truncated, nearest) in cases:
                with self.subTest(status=status, mode=mode):
                    journal.write_text(
                        HEADER + f'01.01.2025 03:00,01.01.2025 03:01,STOP,{net_a},1/1\n'
                        f'01.01.2025 03:01,01.01.2025 03:02,STOP,{net_b},1/1\n'
                        '01.01.2025 03:02,01.01.2025 03:03,STOP,9.99,1/1\n'
                        '01.01.2025 03:04,01.01.2025 03:05,STOP,9.99,1/1\n',
                        encoding='utf-8',
                    )
                    local = [trade(0, 1, gain, reason='SIGNAL_STOP'), trade(1, 2, loss),
                             trade(2, 4, 0), trade(4, 5, 0, filled=2)]
                    report = compare_deals(journal, local)
                    self.assertEqual(report['matching_entries'], 4)
                    self.assertEqual(report['closed_balance_rounding_selection'],
                                     dict(requested='auto', selected=mode, status=status,
                                          compared_closed_deals=0 if status == 'no_comparable_net' else 2,
                                          matches={'truncate': truncated, 'half_up': nearest}))

    def test_earlier_exit_difference_precedes_unmatched_entries(self):
        local = [dict(entry_utc='2025-01-01T00:00:00+00:00',
                      exit_utc='2025-01-01T00:12:00+00:00',
                      exit_reason='SIGNAL', filled=1, net=1, funding=0)]
        with TemporaryDirectory() as directory:
            platform = Path(directory) / 'deals.csv'
            platform.write_text(HEADER +
                                '01.01.2025 03:10,01.01.2025 03:20,SIGNAL,1,1/2\n' +
                                '01.01.2025 03:00,01.01.2025 03:05,STOP,-1,2/2\n',
                                encoding='utf-8')
            result = compare_deals(platform, local)

        first = result['first_difference']
        self.assertEqual(first['kind'], 'exit')
        self.assertEqual(first['at_utc'], '2025-01-01T00:05:00+00:00')
        self.assertEqual(first['fields'], ['exit', 'reason', 'filled'])
        self.assertEqual(first['veles']['filled'], 2)
        self.assertEqual(first['local']['exit_reason'], 'SIGNAL')
        self.assertEqual(result['only_platform_entries'], ['2025-01-01T03:10:00+03:00'])

    def test_grid_difference_uses_exit_time_and_leaves_matched_rows_unchanged(self):
        local = [dict(entry_utc='2025-01-01T00:00:00+00:00',
                      exit_utc='2025-01-01T00:05:00+00:00',
                      exit_reason='SIGNAL', filled=1, net=1, funding=0)]
        with TemporaryDirectory() as directory:
            platform = Path(directory) / 'deals.csv'
            platform.write_text(HEADER + '01.01.2025 03:00,01.01.2025 03:05,SIGNAL,1,2/2\n',
                                encoding='utf-8')
            result = compare_deals(platform, local)
            local[0]['filled'] = 2
            self.assertIsNone(compare_deals(platform, local)['first_difference'])
            open_deal = compare_deals(platform, [], local_open=local[0])['first_difference']

        first = result['first_difference']
        self.assertEqual(first['kind'], 'grid_count')
        self.assertEqual(first['at_utc'], '2025-01-01T00:05:00+00:00')
        self.assertEqual(first['fields'], ['filled'])
        self.assertEqual(result['matching_exit_times'], 1)
        self.assertEqual(result['matching_grid_fills'], 0)
        self.assertEqual(open_deal['fields'], ['exit'])
        self.assertIsNone(open_deal['local']['exit_utc'])

    def test_next_open_diagnostic_keeps_last_signal_without_using_excluded_open(self):
        above = close_below(101)
        above['operator'] = 'gt'
        settings = {
            'period': {'start_ms': 0, 'end_ms': 3*MINUTE},
            'execution': {'allow_entry_on_exit_bar': False},
            'engine': dict(deposit_usdt=100, leverage=1, mode='SIMPLE', side=1, maker_fee=0,
                           taker_fee=0, offsets=[0], weights=[1], exit='fixed', pnl=.01,
                           stop=None, slippage=0, reinvest=0, next_open=True),
            'strategy': {'entry_groups': [[above]], 'exit_groups': [[close_below(0)]],
                         'evaluation_schedule': 'union_closes'},
            'service_fee_model': {'monthly_cap_usdt': 0, 'positive_gross_share': 0},
        }
        instrument = {'priceFilter': {'tickSize': '.01'},
                      'lotSizeFilter': {'qtyStep': '.01', 'minOrderQty': '.01'}}
        outputs = []
        for excluded_open in (120, 150):
            rows = [[0, 100, 100, 100, 100, 1, 100], [MINUTE, 102, 102, 102, 102, 1, 102],
                    [2*MINUTE, excluded_open, excluded_open, 103, 103, 1, 103]]
            prepared = PreparedReplay(ClosedSeries(rows, {}), rows, {}, instrument)
            result, trades, _, scheduled = replay_prepared(settings, prepared, diagnose_at=2*MINUTE)
            self.assertEqual(trades, [])
            self.assertIn(2*MINUTE, scheduled)
            self.assertTrue(result['diagnostic']['entry_signal'])
            self.assertEqual(result['diagnostic']['entry_outcome'], 'opened')
            self.assertEqual(result['open_position']['average_entry'], excluded_open)
            self.assertEqual(result['next_open_deferrals'], [])
            outputs.append(result)
            exact_window = dict(settings, period={'start_ms': 0, 'end_ms': 2*MINUTE})
            exact, _, _, scheduled = replay_prepared(exact_window, prepared, diagnose_at=2*MINUTE)
            self.assertEqual(exact['diagnostic']['entry_outcome'], 'next_open_outside_window')
            self.assertIsNone(exact['open_position'])
            self.assertEqual(scheduled, {2*MINUTE})
            plain, _, _, scheduled = replay_prepared(exact_window, prepared)
            self.assertEqual(plain['next_open_deferrals'], exact['next_open_deferrals'])
            self.assertEqual(scheduled, {2*MINUTE})
        self.assertNotEqual(outputs[0]['open_position'], outputs[1]['open_position'])

    def test_replay_coverage_excludes_a_check_on_the_opening_boundary(self):
        settings = {
            'period': {'start_ms': MINUTE, 'end_ms': 2*MINUTE},
            'execution': {'allow_entry_on_exit_bar': False},
            'engine': dict(deposit_usdt=100, leverage=1, mode='SIMPLE', side=1, maker_fee=0,
                           taker_fee=0, offsets=[0], weights=[1], exit='fixed', pnl=.01,
                           stop=None, slippage=0, reinvest=0),
            'strategy': {'entry_groups': [[close_below(105)]], 'exit_groups': [[close_below(0)]],
                         'evaluation_schedule': 'union_closes'},
            'service_fee_model': {'monthly_cap_usdt': 0, 'positive_gross_share': 0},
        }
        rows = [[i*MINUTE, p, p, p, p, 1, p] for i, p in enumerate((100, 110, 106))]
        instrument = {'priceFilter': {'tickSize': '.01'},
                      'lotSizeFilter': {'qtyStep': '.01', 'minOrderQty': '.01'}}
        prepared = PreparedReplay(ClosedSeries(rows, {}), rows, {}, instrument)
        result, _, _, scheduled = replay_prepared(settings, prepared)
        self.assertEqual(scheduled, set())
        self.assertEqual(result['raw_entry_signals'], 0)
        self.assertEqual(result['signal_coverage']['entry'], {
            'status': 'INCOMPLETE', 'groups': [{'checked': 0, 'undefined': 0}],
        })

    def test_empty_export_clears_trades_from_a_previous_run(self):
        with TemporaryDirectory() as directory:
            path = Path(directory) / 'trades.csv'
            write_rows(path, [{'quantity': 1}])
            self.assertIn('1', path.read_text(encoding='utf-8'))
            write_rows(path, [])
            self.assertEqual(path.read_bytes(), b'')

    def test_signal_coverage_reports_undefined_indicator_through_cache(self):
        rows = [[t * MINUTE, 100, 100, 100, 100, 1, 100] for t in range(5)]
        argument = {'name': 'Relative Strength Index', 'method': 'closed', 'tf': 1, 'period': 14}
        groups = [[{'left': argument, 'operator': 'gt', 'right': {'name': 'Constant', 'value': 50}}]]
        prepared = PreparedReplay(ClosedSeries(rows, {}), rows, {}, {})
        for _ in range(2):
            coverage = {}
            result = prepared.signal_events(groups, 0, 5 * MINUTE, 'union_closes', coverage=coverage)
            self.assertFalse(result)
            self.assertEqual(coverage, {'status': 'INCOMPLETE', 'groups': [{'checked': 4, 'undefined': 4}]})

    def test_configured_signal_replay_exports_rejected_add_and_keeps_retry(self):
        prices = [100, 83, 78, 120]
        rows = [[i*MINUTE, p, p, p, p, 1, p] for i, p in enumerate(prices)]
        instrument = {
            'priceFilter': {'tickSize': '.01'},
            'lotSizeFilter': {'qtyStep': '.01', 'minOrderQty': '.01', 'minNotionalValue': '5'},
        }
        config = {
            'schema_version': 1, 'market': {'symbol': 'fixture'},
            'period': {'start_ms': 0, 'end_ms': len(rows)*MINUTE},
            'execution': {'allow_entry_on_exit_bar': False},
            'engine': dict(deposit_usdt=11, leverage=1, mode='SIGNAL', side=1, maker_fee=0,
                           taker_fee=0, offsets=[0, .1], weights=[1, 1], exit='fixed',
                           pnl=.1, stop=None, slippage=0, reinvest=0),
            'strategy': {'entry_groups': [[close_below(101)]], 'exit_groups': [[close_below(0)]],
                         'add_groups': [[close_below(85)]], 'evaluation_schedule': 'union_closes'},
            'service_fee_model': {'monthly_cap_usdt': 0, 'positive_gross_share': 0},
        }
        with TemporaryDirectory() as directory:
            root = Path(directory)
            config_path = root/'config.json'
            config_path.write_text(json.dumps(config), encoding='utf-8')
            with (patch('simulator.run.load_data', return_value=(rows, rows, {}, instrument, {}, {})),
                  redirect_stdout(StringIO())):
                run(config_path, root/'out')
            result, = json.loads((root/'out/results.json').read_bytes())['results']
        self.assertNotIn('diagnostic', result)
        self.assertEqual(result['rejected'], [])
        self.assertTrue(result['order_rejections_observed'])
        self.assertEqual(result['order_execution_assessment'], {
            'status': 'REJECTED', 'reasons': ['signal_add_order_rejected'],
        })
        rejection, = result['rejected_adds']
        self.assertEqual((rejection['price'], rejection['quantity']), (83, .06))
        self.assertEqual(rejection['minimums_failed'], ['notional'])
        self.assertIsNone(rejection['protection']['ordinary_stop'])
        self.assertEqual(result['closed'], 1)

    def test_cli_compares_metrics_and_deals_with_verified_sources(self):
        prices = [100, 100, 98, 98, 104, 104]
        rows = [[i*MINUTE, p, p, p, p, 1, p] for i, p in enumerate(prices)]
        market = {'symbol': 'FIXTUREUSDT', 'contractType': 'LinearPerpetual', 'settleCoin': 'USDT'}
        instrument = dict(market, **{
            'priceFilter': {'tickSize': '.01'},
            'lotSizeFilter': {'qtyStep': '.01', 'minOrderQty': '.01'},
        })
        exit_condition = close_below(103)
        exit_condition['operator'] = 'gt'
        config = {
            'schema_version': 1,
            'market': market,
            'period': {'start_ms': MINUTE, 'end_ms': len(rows)*MINUTE},
            'execution': {'allow_entry_on_exit_bar': False},
            'engine': {
                'deposit_usdt': 20, 'leverage': 5, 'mode': 'SIMPLE', 'side': 1,
                'maker_fee': 0, 'taker_fee': 0, 'offsets': [0], 'weights': [1],
                'exit': 'signal', 'pnl': 0.005, 'stop': None, 'slippage': 0, 'reinvest': 0,
            },
            'strategy': {
                'entry_groups': [[close_below(99)]], 'exit_groups': [[exit_condition]],
                'evaluation_schedule': 'per_group',
                'group_schedules': {
                    'entry': [{'mode': 'fixed_closes', 'intervals': [2]}],
                    'exit': [{'mode': 'argument_closes'}],
                },
            },
            'service_fee_model': {'monthly_cap_usdt': 0, 'positive_gross_share': 0},
        }
        with TemporaryDirectory() as directory:
            root = Path(directory)

            def save(name, payload):
                file = root / name
                file.write_text(json.dumps(payload), encoding='utf-8')
                return dict(path=name, sha256=digest(file))

            config['data'] = dict(
                source_interval_minutes=1, instrument=save('instrument.json', [instrument]),
                trade=[save('trade.json', rows)], mark=[save('mark.json', [row[:5] for row in rows])],
                funding=[], warm={},
            )
            reference_url = 'https://example.invalid/backtests/fixture'
            config['reference'] = save(
                'reference.json', dict(url=reference_url, platform_results=dict(
                    closed_net_usdt=6, closed_trades=1, stop_exits=0,
                )),
            )
            platform = root / 'deals.csv'
            platform.write_text(HEADER + '01.01.1970 03:03,01.01.1970 03:05,SIGNAL,6,1/1\n',
                                encoding='utf-8')
            config['comparison_deals'] = {'path': platform.name, 'sha256': digest(platform)}
            path = root / 'config.json'
            path.write_text(json.dumps(config), encoding='utf-8')
            output = root / 'output'
            completed = subprocess.run(
                [sys.executable, '-B', '-m', 'simulator.run', '--config', str(path), '--out', str(output)],
                cwd=Path(__file__).resolve().parents[2], capture_output=True, text=True, check=False,
            )
            self.assertEqual(completed.returncode, 0, completed.stderr)
            result = json.loads((output / 'results.json').read_text(encoding='utf-8'))
            comparison = result['comparison']
            self.assertEqual(comparison['reference_url'], reference_url)
            self.assertEqual((comparison['closed_delta'], comparison['stop_delta']), (0, 0))
            self.assertAlmostEqual(comparison['net_delta'], .12)
            self.assertEqual(comparison['deals']['platform_rows'], 1)
            self.assertEqual(comparison['deals']['local_rows'], 1)
            self.assertEqual(comparison['deals']['matching_entries'], 0)
            first = comparison['deals']['first_difference']

            for key, error in (
                ('reference', 'Platform evidence hash mismatch'),
                ('comparison_deals', 'Platform deal evidence hash mismatch'),
            ):
                with self.subTest(tampered=key):
                    file = root / config[key]['path']
                    original = file.read_bytes()
                    file.write_bytes(original + b'\n')
                    with redirect_stdout(StringIO()), self.assertRaisesRegex(ValueError, error):
                        run(path, root / 'invalid')
                    self.assertFalse((root / 'invalid/results.json').exists())
                    file.write_bytes(original)

        self.assertEqual(result['results'][0]['closed'], 1)
        self.assertEqual(first['kind'], 'entry')
        self.assertEqual(first['at_utc'], '1970-01-01T00:03:00+00:00')
        self.assertEqual(first['local_trace_status'], 'captured')
        trace = first['local_trace']
        self.assertEqual(trace['close'], 98)
        self.assertEqual(trace['entry_outcome'], 'no_signal')
        self.assertIsNone(trace['position_before'])
        group = trace['signal_checks']['entry']['groups'][0]
        self.assertEqual(group['checked_at_utc'], '1970-01-01T00:02:00+00:00')
        self.assertFalse(group['checked_at_event'])
        condition = group['filters'][0]
        self.assertEqual(condition['left']['value'], 100)
        self.assertEqual(condition['left']['candle_close_utc'], '1970-01-01T00:02:00+00:00')
        self.assertFalse(condition['matched'])
