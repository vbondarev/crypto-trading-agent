"""Exercise the prepared candle cache through the simulator data loader."""
import csv
import hashlib
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

from simulator import data, run
from simulator.indicators import MINUTE, iso


class SimulatorDataCacheTests(unittest.TestCase):
    def setUp(self):
        self.directory = Path(self.enterContext(TemporaryDirectory()))
        self.market = {'symbol': 'TESTUSDT', 'contractType': 'LinearPerpetual', 'settleCoin': 'USDT'}
        self.trade = [[t * MINUTE, 100, 101, 99, 100, 1.25, 125.0] for t in range(4)]
        self.config = {
            'market': self.market,
            'period': {'start_ms': 2 * MINUTE, 'end_ms': 4 * MINUTE},
            'data': {
                'source_interval_minutes': 1,
                'instrument': self.write_source('instrument.json', [self.market]),
                'trade': [self.write_source('trade.json', self.trade)],
                'mark': [self.write_source('mark.json', [row[:5] for row in self.trade])],
                'funding': [self.write_source('funding.json', [{
                    'symbol': self.market['symbol'], 'fundingRateTimestamp': '60000',
                    'fundingRate': '0.0001',
                }])],
                'warm': {'2': dict(self.write_source(
                    'warm.json', [[-2 * MINUTE, 100, 101, 99, 100, 1.25, 125.0],
                                  [-MINUTE, 100, 101, 99, 100, 1.25, 125.0]]),
                    source_interval_minutes=1)},
            },
        }

    def write_source(self, name, rows):
        payload = json.dumps(rows).encode('utf-8')
        (self.directory / name).write_bytes(payload)
        return {'path': name, 'sha256': hashlib.sha256(payload).hexdigest()}

    def read(self):
        return data.load_data(self.config, self.directory)

    def cache_files(self):
        return list(self.directory.glob('.simulator-cache/*.bin'))

    def test_warm_cache_preserves_validated_data_and_skips_minute_json(self):
        original = self.read()
        self.assertEqual(len(self.cache_files()), 1)
        with patch.object(data, 'read_bars', wraps=data.read_bars) as read_bars:
            self.assertEqual(self.read(), original)
        decoded_paths = {spec['path'] for call in read_bars.call_args_list for spec in call.args[0]}
        self.assertTrue(decoded_paths.isdisjoint({'trade.json', 'mark.json'}))

    def test_tampered_source_is_rejected_on_cache_hit(self):
        self.read()
        path = self.directory / 'trade.json'
        original = path.read_bytes()
        changed = original.replace(b'125.0', b'135.0', 1)
        self.assertNotEqual(changed, original)
        self.assertEqual(len(changed), len(original))
        path.write_bytes(changed)
        with self.assertRaisesRegex(ValueError, 'Input hash mismatch:.*trade.json'):
            self.read()

    def test_corrupt_binary_cache_is_rebuilt(self):
        original = self.read()
        cache, = self.cache_files()
        valid = cache.read_bytes()
        payload = bytearray(valid)
        payload[-40] ^= 1
        cache.write_bytes(payload)
        self.assertEqual(self.read(), original)
        self.assertEqual(cache.read_bytes(), valid)

    def test_cache_key_changes_with_source_digests(self):
        original = self.read()
        original_specs = self.config['data']['trade']
        self.trade[0][6] = 126.0
        self.config['data']['trade'] = [self.write_source('updated-trade.json', self.trade)]
        updated = self.read()
        self.assertEqual(updated[0][0][6], 126.0)
        self.config['data']['trade'] = original_specs
        self.assertEqual(self.read(), original)

    def test_each_window_is_validated_against_the_same_full_cached_rows(self):
        self.config['data']['minute_start_ms'] = MINUTE
        self.assertEqual(self.read()[0][0][0], MINUTE)
        del self.config['data']['minute_start_ms']
        self.assertEqual(self.read()[0][0][0], 0)
        self.assertEqual(len(self.cache_files()), 1)
        self.config['period']['end_ms'] = 5 * MINUTE
        with self.assertRaisesRegex(ValueError, 'History does not cover'):
            self.read()

    def test_cache_unavailable_still_uses_validated_originals(self):
        (self.directory / '.simulator-cache').write_text('unavailable', encoding='utf-8')
        self.assertEqual(self.read()[0], self.trade)

    def test_rejects_embedded_wrong_market_and_off_minute_window(self):
        spec = self.write_source('foreign-trade.json', {
            'retCode': 0, 'result': {'symbol': 'OTHERUSDT', 'category': 'linear', 'list': self.trade},
        })
        with patch.dict(self.config['data'], {'trade': [spec]}):
            with self.assertRaisesRegex(ValueError, 'Market metadata mismatch'):
                self.read()
        self.config['period']['end_ms'] -= 1
        with self.assertRaisesRegex(ValueError, 'minute-aligned'):
            self.read()

    def test_funding_coverage_distinguishes_missing_from_zero(self):
        schedule = {'fundingInterval': 2}
        self.assertEqual(data.funding_coverage({}, schedule, 0, 4 * MINUTE)['missing'], 2)
        present = {0: 0, 2 * MINUTE: 0}
        self.assertEqual(data.funding_coverage(present, schedule, 0, 4 * MINUTE)['status'], 'COMPLETE')

    def test_rejects_wrong_market_gapped_trade_and_misaligned_mark(self):
        wrong_market = [dict(self.market, symbol='OTHERUSDT')]
        shifted_mark = [[row[0] + MINUTE, *row[1:5]] for row in self.trade]
        cases = (
            ('instrument', wrong_market, 'Instrument identity mismatch'),
            ('trade', self.trade[:1] + self.trade[2:], 'Missing or discontinuous candles'),
            ('mark', shifted_mark, 'Trade and Mark timelines differ'),
        )
        for source, rows, error in cases:
            spec = self.write_source(f'invalid-{source}.json', rows)
            value = spec if source == 'instrument' else [spec]
            with self.subTest(source=source), patch.dict(self.config['data'], {source: value}):
                with self.assertRaisesRegex(ValueError, error):
                    self.read()

    def test_full_candle_long_resolves_fixed_take_and_stop_from_verified_ticks(self):
        # Prices reproduce the LINKUSDT candle, grid and fixed exit levels.
        candles = [
            [0, 10.552, 10.552, 10.552, 10.552, 1, 10.552],
            [MINUTE, 10.552, 10.552, 10.472, 10.530, 1, 10.530],
            [2 * MINUTE, 10.530, 10.605, 10.222, 10.383, 6, 62.599],
        ]
        instrument = dict(self.market, priceFilter={'tickSize': '.001'},
                          lotSizeFilter={'qtyStep': '.1', 'minOrderQty': '.1'})
        close_above_zero = {
            'left': {'name': 'Candle', 'tf': 1, 'method': 'closed', 'source': 'CLOSE'},
            'operator': 'gt', 'right': {'name': 'Constant', 'value': 0},
        }
        config = {
            'schema_version': 1,
            'market': self.market,
            'period': {'start_ms': MINUTE, 'end_ms': 3 * MINUTE},
            'execution': {'veles_calculation': 'Full Candle', 'allow_entry_on_exit_bar': False},
            'strategy': {
                'evaluation_schedule': 'union_closes',
                'entry_groups': [[close_above_zero]],
                'exit_groups': [[dict(close_above_zero, operator='lt')]],
            },
            'engine': {
                'deposit_usdt': 100, 'leverage': 1, 'maker_fee': .0002, 'taker_fee': .00055,
                'weights': [.5, .5], 'offsets': [0, .0075], 'mode': 'CUSTOM', 'side': 1,
                'exit': 'fixed', 'pnl': .006, 'stop': .018, 'stop_basis': 'last_fill_percent',
                'slippage': 0, 'reinvest': 0, 'next_open': True,
            },
            'service_fee_model': {'monthly_cap_usdt': 0, 'positive_gross_share': 0},
            'data': {
                'source_interval_minutes': 1, 'instrument': self.write_source('instrument.json', [instrument]),
                'trade': [self.write_source('trade.json', candles)],
                'mark': [self.write_source('mark.json', [row[:5] for row in candles])],
                'funding': [], 'warm': {},
            },
        }
        cases = (
            ('take_first', ['10.575', '10.605', '10.283', '10.222'], 'TP', 10.575),
            ('stop_first', ['10.283', '10.222', '10.575', '10.605'], 'STOP', 10.283),
            ('without_ticks', None, 'STOP', 10.283),
        )
        timestamps = ['120.0001', '121.192', '122', '146.141', '147', '179.9999']
        config_path = self.directory / 'replay.json'
        for name, touches, reason, price in cases:
            with self.subTest(case=name):
                config['data'].pop('trade_ticks', None)
                if touches is not None:
                    ticks = [[stamp, self.market['symbol'], value, '1'] for stamp, value in
                             zip(timestamps, ['10.531', *touches, '10.383'], strict=True)]
                    spec = self.write_source('ticks.json', ticks)
                    config['data']['trade_ticks'] = [dict(spec, minute_ms=2 * MINUTE)]
                config_path.write_text(json.dumps(config), encoding='utf-8')
                output = self.directory / name
                report = run.run(config_path, output)
                with (output / 'configured-trades.csv').open(encoding='utf-8', newline='') as f:
                    trade, = csv.DictReader(f)
                self.assertEqual((trade['exit_reason'], float(trade['exit_price'])), (reason, price))
                self.assertEqual(trade['exit_utc'], iso(3 * MINUTE))
                self.assertEqual(trade['filled'], '2')
                self.assertAlmostEqual(float(trade['quantity']), 9.4)
                self.assertEqual(report['results'][0]['open_count'], 0)
                self.assertEqual(report['inputs_sha256'].get(str((self.directory / 'ticks.json').resolve())),
                                 spec['sha256'] if touches is not None else None)

    def test_rejects_incomplete_trade_ticks_even_when_the_price_extremes_match(self):
        minute = 2 * MINUTE
        ticks = [[120, self.market['symbol'], '99', '.25'],
                 [121, self.market['symbol'], '101', '.25'],
                 [122, self.market['symbol'], '100', '.5']]
        self.config['data']['trade_ticks'] = [dict(self.write_source('ticks.json', ticks), minute_ms=minute)]
        with self.assertRaisesRegex(ValueError, 'Trade ticks do not match candle high, low, close and volume'):
            data.load_trade_ticks(self.config, self.directory, self.trade, {})


if __name__ == '__main__':
    unittest.main()
