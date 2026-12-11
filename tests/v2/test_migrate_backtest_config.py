import hashlib
import json
import os
import shutil
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from tools import migrate_backtest_config as migration


FIXTURES = Path(__file__).resolve().parents[1] / 'Simulator.Core.Tests' / 'Fixtures'
PAIR = FIXTURES / 'ConfigMigration'


def read(path):
    return json.loads(path.read_text(encoding='utf-8'))


def archive_files(data):
    yield data['instrument']
    for kind in ('trade', 'mark', 'funding'):
        yield from data[kind]
    yield from data['warm'].values()


class BacktestConfigMigrationTests(unittest.TestCase):
    def test_control_pairs_are_reproducible(self):
        for name in ('ada', 'signal-null', 'signal-zero'):
            with self.subTest(name=name):
                source = PAIR / f'{name}.python.json'
                output = PAIR / 'dotnet' / f'{name}.json'
                expected = read(output)
                before = source.read_bytes()
                converted = migration.convert(read(source), source.parent, output.parent)
                self.assertEqual(expected, converted)
                self.assertEqual(before, source.read_bytes())
        self.assertIsNone(read(PAIR / 'dotnet/signal-null.json')['options']['signal_take_threshold'])
        self.assertEqual(0, read(PAIR / 'dotnet/signal-zero.json')['options']['signal_take_threshold'])

    def test_relocation_keeps_history_paths_hashes_and_warmup(self):
        with tempfile.TemporaryDirectory() as work:
            folder = Path(work)
            history = folder / 'history'
            shutil.copytree(FIXTURES / 'S02.02', history)
            config = read(PAIR / 'ada.python.json')
            config.update({key: value for key, value in read(history / 'inner.json').items()})
            source = history / 'strategy.json'
            source.write_text(json.dumps(config), encoding='utf-8')
            output = folder / 'results' / 'strategy.json'
            output.parent.mkdir()
            source_bytes = source.read_bytes()
            assets = {
                (source.parent / spec['path']).resolve(): spec['sha256'] for spec in archive_files(config['data'])
            }

            migration.migrate(source, output)

            converted = read(output)['data']
            self.assertEqual(config['data']['minute_start_ms'], converted['minute_start_ms'])
            self.assertEqual(config['data']['warm']['2']['source_interval_minutes'],
                             converted['warm']['2']['source_interval_minutes'])
            self.assertEqual(assets, {
                (output.parent / spec['path']).resolve(): spec['sha256'] for spec in archive_files(converted)
            })
            self.assertEqual(source_bytes, source.read_bytes())
            for path, digest in assets.items():
                self.assertEqual(digest, hashlib.sha256(path.read_bytes()).hexdigest())

    def test_cross_volume_paths_are_absolute(self):
        source = PAIR / 'ada.python.json'
        with patch.object(migration.os.path, 'relpath', side_effect=ValueError('different drives')):
            converted = migration.convert(read(source), source.parent, source.parent)
        self.assertEqual((PAIR / '../Landing/trade.json').resolve(), Path(converted['data']['trade'][0]['path']))

    def test_service_fee_settings_are_omitted_only_when_both_are_zero(self):
        source = PAIR / 'ada.python.json'
        config = read(source)
        for cap, share in ((50, .2), (0, .2), (50, 0), (0, 0)):
            with self.subTest(cap=cap, share=share):
                settings = {'monthly_cap_usdt': cap, 'positive_gross_share': share}
                config['service_fee_model'] = settings
                converted = migration.convert(config, source.parent, source.parent)
                self.assertEqual(settings if cap or share else None, converted.get('service_fee_model'))

    def test_invalid_service_fee_does_not_publish_a_config(self):
        for key in ('monthly_cap_usdt', 'positive_gross_share'):
            for value in (-1, float('inf'), float('nan'), 10**400):
                with self.subTest(key=key, value=value), tempfile.TemporaryDirectory() as work:
                    source = Path(work) / 'source.json'
                    output = source.with_name('converted.json')
                    config = read(PAIR / 'ada.python.json')
                    config['service_fee_model'][key] = value
                    source.write_text(json.dumps(config), encoding='utf-8')
                    with self.assertRaises(ValueError) as raised:
                        migration.migrate(source, output)
                    self.assertIn(f'service_fee_model.{key}', str(raised.exception))
                    self.assertFalse(output.exists())

    def test_only_the_known_legacy_signal_exit_alias_is_mapped(self):
        source = PAIR / 'signal-zero.python.json'
        config = read(source)
        config['engine']['pnl'] = .025
        expected = migration.convert(config, source.parent, source.parent)
        config['engine']['exit'] = 'sar5-pnl2.5'
        actual = migration.convert(config, source.parent, source.parent)
        self.assertEqual('signal', actual['options']['exit'])
        self.assertEqual(.025, actual['options']['signal_take_threshold'])
        self.assertEqual(expected['strategy'], actual['strategy'])
        config['engine']['exit'] = 'sar5-pnl3'
        with self.assertRaisesRegex(ValueError, r'engine\.exit'):
            migration.convert(config, source.parent, source.parent)

    def test_archived_signal_exit_aliases_keep_groups_threshold_and_entry_type(self):
        source = PAIR / 'signal-zero.python.json'
        for alias, threshold, offset in (('sar5-close15-pnl0.7', .007, 0),
                                         ('indicator', None, 0), ('indicator', None, .001)):
            with self.subTest(alias=alias, offset=offset):
                config = read(source)
                config['engine'].update(pnl=threshold, first_order_offset=offset)
                expected = migration.convert(config, source.parent, source.parent)
                config['engine']['exit'] = alias
                actual = migration.convert(config, source.parent, source.parent)
                self.assertEqual(expected['strategy'], actual['strategy'])
                self.assertEqual('signal', actual['options']['exit'])
                self.assertEqual(threshold, actual['options']['signal_take_threshold'])
                self.assertEqual(offset, actual['options']['first_order_offset'])

    def test_tick_minute_hash_and_file_survive_relocation(self):
        source = PAIR / 'ada.python.json'
        config = read(source)
        spec = dict(config['data']['trade'][0], minute_ms=config['period']['start_ms'])
        config['data']['trade_ticks'] = [spec]
        target = PAIR / 'dotnet'
        migrated = migration.convert(config, source.parent, target)['data']['trade_ticks']
        self.assertEqual(1, len(migrated))
        self.assertEqual(spec['minute_ms'], migrated[0]['minute_ms'])
        self.assertEqual(spec['sha256'], migrated[0]['sha256'])
        self.assertEqual((source.parent / spec['path']).resolve(), (target / migrated[0]['path']).resolve())

        for field in ('minute_ms', 'duplicate', 'sha256'):
            with self.subTest(field=field):
                config['data']['trade_ticks'] = [dict(spec)]
                if field == 'duplicate':
                    config['data']['trade_ticks'].append(dict(spec))
                else:
                    config['data']['trade_ticks'][0][field] = spec['minute_ms'] + 1 if field == 'minute_ms' else 'bad'
                with self.assertRaisesRegex(ValueError, r'data\.trade_ticks'):
                    migration.convert(config, source.parent, target)

    def test_rejects_bad_version_unknown_engine_parameter_and_reference(self):
        for field in ('schema_version', 'engine.unknown_option', 'reference'):
            with self.subTest(field=field), tempfile.TemporaryDirectory() as work:
                source = Path(work) / 'source.json'
                output = source.with_name('converted.json')
                config = read(PAIR / 'ada.python.json')
                if field == 'schema_version':
                    config[field] = 2
                elif field == 'reference':
                    config[field] = {'path': 'veles.json', 'sha256': '0' * 64}
                else:
                    config['engine']['unknown_option'] = 1
                source.write_text(json.dumps(config), encoding='utf-8')

                with self.assertRaises(ValueError) as raised:
                    migration.migrate(source, output)
                self.assertIn(str(source.resolve()), str(raised.exception))
                self.assertIn(field, str(raised.exception))
                self.assertFalse(output.exists())

    def test_rejects_numeric_values_outside_dotnet_ranges(self):
        cases = {
            'strategy.entry_groups[0][0].right.k': {'name': 'Bollinger Bands (Lower)', 'k': 0},
            'strategy.entry_groups[0][0].right.offset': {'name': 'Arnaud Legoux Moving Average', 'offset': 2},
            'strategy.entry_groups[0][0].right.period': {'name': 'Least Squares Moving Average', 'period': 1},
            'engine.max_resting_limits': 2_147_483_648,
            'strategy.group_schedules.entry[0].intervals[0]': 2_147_483_648,
        }
        for field, value in cases.items():
            with self.subTest(field=field), tempfile.TemporaryDirectory() as work:
                source = Path(work) / 'source.json'
                output = source.with_name('converted.json')
                config = read(PAIR / 'ada.python.json')
                if field.startswith('strategy.entry_groups'):
                    config['strategy']['entry_groups'][0][0]['right'] = {'tf': 15, 'method': 'closed', **value}
                elif field.startswith('strategy.group_schedules'):
                    config['strategy'].update(evaluation_schedule='per_group', group_schedules={
                        'entry': [{'mode': 'fixed_closes', 'intervals': [value]}],
                        'exit': [{'mode': 'argument_closes'}],
                    })
                else:
                    config['engine']['max_resting_limits'] = value
                source.write_text(json.dumps(config), encoding='utf-8')

                with self.assertRaises(ValueError) as raised:
                    migration.migrate(source, output)
                self.assertIn(str(source.resolve()), str(raised.exception))
                self.assertIn(field, str(raised.exception))
                self.assertFalse(output.exists())

    def test_existing_source_or_destination_is_never_replaced(self):
        with tempfile.TemporaryDirectory() as work:
            source = Path(work) / 'source.json'
            shutil.copyfile(PAIR / 'ada.python.json', source)
            output = source.with_name('output.json')
            output.write_bytes(b'keep this file')
            for path in (source, output):
                with self.subTest(path=path):
                    before = path.read_bytes()
                    with self.assertRaises(ValueError):
                        migration.migrate(source, path)
                    self.assertEqual(before, path.read_bytes())
            self.assertEqual({source, output}, set(source.parent.iterdir()))

    def test_destination_created_during_publication_wins(self):
        with tempfile.TemporaryDirectory() as work:
            output = Path(work) / 'converted.json'
            operation = 'rename' if os.name == 'nt' else 'link'
            publish_file = getattr(os, operation)

            def race(temporary, destination):
                destination.write_bytes(b'published by someone else')
                publish_file(temporary, destination)

            with patch.object(migration.os, operation, side_effect=race), self.assertRaises(FileExistsError):
                migration.publish(b'new data', output)
            self.assertEqual(b'published by someone else', output.read_bytes())
            self.assertEqual([output], list(output.parent.iterdir()))


if __name__ == '__main__':
    unittest.main()
