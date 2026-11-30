import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import Mock

TOOLS = Path(__file__).resolve().parents[2] / 'tools'
sys.path.insert(0, str(TOOLS))
import bybit_funding_cache as cache


def funding_page(*entries):
    return {
        'retCode': 0,
        'result': {
            'category': 'linear',
            'list': [{'symbol': 'XRPUSDT', 'fundingRateTimestamp': str(timestamp),
                      'fundingRate': str(rate)} for timestamp, rate in entries],
        },
    }


class BybitFundingCacheTests(unittest.TestCase):
    def setUp(self):
        self.directory = Path(self.enterContext(TemporaryDirectory()))
        self.get = Mock()
        self.pages = {39: funding_page((30, 0.001), (20, -0.001)),
                      19: funding_page((10, 0.002))}
        self.get.side_effect = lambda endpoint, **request: self.pages[request['endTime']]

    def collect(self):
        return cache.funding_history(
            self.directory, 10, 40, category='linear', symbol='XRPUSDT',
            fetch=self.get, archive_label='1969-1970',
        )

    def write_json(self, path, value):
        path.write_text(json.dumps(value), encoding='utf-8')

    def requested_cursors(self):
        return [call.kwargs['endTime'] for call in self.get.call_args_list]

    def test_cold_and_warm_runs_return_identical_data(self):
        result = self.collect()
        self.assertEqual(result, ({30: 0.001, 20: -0.001, 10: 0.002}, list(self.pages.values())))
        self.assertEqual(self.requested_cursors(), [39, 19])
        self.get.reset_mock()
        self.assertEqual(self.collect(), result)
        self.get.assert_not_called()

    def test_resumes_at_first_missing_page(self):
        self.get.side_effect = [self.pages[39], TimeoutError('interrupted')]
        with self.assertRaises(TimeoutError):
            self.collect()
        self.get.reset_mock()
        self.get.side_effect = [self.pages[19]]
        self.assertEqual(self.collect()[1], list(self.pages.values()))
        self.assertEqual(self.requested_cursors(), [19])

    def test_refetches_only_the_corrupt_page(self):
        expected = self.collect()
        for path in (self.directory / 'funding-pages').glob('*.json'):
            if json.loads(path.read_text(encoding='utf-8')) == self.pages[19]:
                path.write_bytes(b'\xff')
                break
        else:
            self.fail('Second page was not saved')
        self.get.reset_mock()
        self.assertEqual(self.collect(), expected)
        self.assertEqual(self.requested_cursors(), [19])

    def test_invalid_response_is_not_cached(self):
        self.get.side_effect = [funding_page((30, 0.001), (30, 0.002))]
        with self.assertRaises(ValueError):
            self.collect()
        self.assertFalse(list(self.directory.glob('funding-pages/*.json')))

    def test_imports_complete_archive_with_exact_bounds_from_report(self):
        label = '1969-1970'
        record = {'label': label, 'start': 10, 'end': 40, 'funding_records': 3}
        self.write_json(self.directory / 'results.json', {'records': [record]})
        self.write_json(self.directory / f'{label}-funding.json', list(self.pages.values()))
        self.assertEqual(self.collect()[1], list(self.pages.values()))
        self.get.assert_not_called()
        self.assertEqual(len(list(self.directory.glob('funding-pages/*.json'))), 2)

    def test_does_not_import_truncated_archive(self):
        label = '1969-1970'
        record = {'label': label, 'start': 10, 'end': 40, 'funding_records': 3}
        self.write_json(self.directory / f'{label}.json', record)
        self.write_json(self.directory / f'{label}-funding.json', [self.pages[39]])
        self.assertEqual(self.collect()[1], list(self.pages.values()))
        self.assertEqual(self.requested_cursors(), [39, 19])


if __name__ == '__main__':
    unittest.main()
