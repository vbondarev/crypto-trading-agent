"""Exercise the prepared candle cache through the simulator data loader."""
import hashlib
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

from simulator import data
from simulator.indicators import MINUTE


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
        self.assertEqual([call.args[0][0]['path'] for call in read_bars.call_args_list], ['warm.json'])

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
        payload = bytearray(cache.read_bytes())
        payload[-40] ^= 1
        cache.write_bytes(payload)
        with patch.object(data, 'read_bars', wraps=data.read_bars) as read_bars:
            self.assertEqual(self.read(), original)
        self.assertEqual(read_bars.call_count, 3)
        self.assertNotEqual(cache.read_bytes(), payload)
        self.assertEqual(self.read(), original)

    def test_cache_key_changes_with_source_digests(self):
        original = self.read()
        self.trade[0][6] = 126.0
        self.config['data']['trade'] = [self.write_source('trade.json', self.trade)]
        updated = self.read()
        self.assertNotEqual(updated[0], original[0])
        self.assertEqual(updated[0][0][6], 126.0)
        self.assertEqual(len(self.cache_files()), 2)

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
        self.assertEqual(self.cache_files(), [])


if __name__ == '__main__':
    unittest.main()
