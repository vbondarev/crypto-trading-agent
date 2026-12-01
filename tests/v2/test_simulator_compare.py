"""Regression coverage for targeted Veles divergence diagnostics."""

import json
from contextlib import redirect_stdout
from io import StringIO
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

from simulator.compare import compare_deals
from simulator.indicators import MINUTE
from simulator.run import digest, run


HEADER = 'entry_msk,exit_msk,reason,net_usdt,grid\n'


def close_below(price):
    return {
        'left': {'name': 'Candle', 'tf': 1, 'source': 'CLOSE', 'method': 'closed'},
        'operator': 'lt',
        'right': {'name': 'Constant', 'value': price},
    }


class DealComparisonTests(unittest.TestCase):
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

    def test_run_reports_filter_values_from_last_scheduled_check(self):
        prices = [100, 100, 98, 98, 104, 104]
        rows = [[i*MINUTE, p, p, p, p, 1, p] for i, p in enumerate(prices)]
        instrument = {
            'priceFilter': {'tickSize': '.01'},
            'lotSizeFilter': {'qtyStep': '.01', 'minOrderQty': '.01'},
        }
        exit_condition = close_below(103)
        exit_condition['operator'] = 'gt'
        config = {
            'schema_version': 1,
            'market': {'symbol': 'XRPUSDT'},
            'period': {'start_ms': 0, 'end_ms': len(rows)*MINUTE},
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
            platform = root / 'deals.csv'
            platform.write_text(HEADER + '01.01.1970 03:03,01.01.1970 03:05,SIGNAL,6,1/1\n',
                                encoding='utf-8')
            config['comparison_deals'] = {'path': platform.name, 'sha256': digest(platform)}
            path = root / 'config.json'
            path.write_text(json.dumps(config), encoding='utf-8')
            with (
                patch('simulator.run.load_data', return_value=(rows, rows, {}, instrument, {}, {})),
                redirect_stdout(StringIO()),
            ):
                result = run(path, root / 'output')
            first = result['comparison']['deals']['first_difference']
            self.assertEqual(first, json.loads((root / 'output/results.json').read_text(
                encoding='utf-8'))['comparison']['deals']['first_difference'])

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
