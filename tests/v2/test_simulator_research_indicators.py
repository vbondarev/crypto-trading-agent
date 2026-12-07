from datetime import datetime, timezone
import hashlib
import json
import math
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest

from simulator.indicators import MINUTE
from simulator.research_indicators import INDICATORS
from simulator.signals import ClosedSeries


REMAINING_CATALOGUE = (
    'Connors RSI', 'Relative Volatility Index', 'Ehlers SuperSmoother',
    'Ichimoku Leading Span A', 'Ichimoku Leading Span B', 'Ichimoku Lagging Span',
    'Mean Reversion Channel (Lower)', 'Mean Reversion Channel (Middle)', 'Mean Reversion Channel (Upper)',
    'Turtle Zone (Lower)', 'Turtle Zone (Middle)', 'Turtle Zone (Upper)',
    'Day of the Month', 'Day of the Week', 'Hour of the Day', 'Volume Spike Detector',
)


def candles(prices, spread=1):
    return [[i * MINUTE, price, price + spread, price - spread, price, i + 1, price * (i + 1)]
            for i, price in enumerate(prices)]


def argument(name, **parameters):
    return dict(name=name, tf=1, method='closed', **parameters)


def condition(left, operator, right):
    return dict(left=left, operator=operator, right=right)


class ResearchIndicatorTests(unittest.TestCase):
    def test_registered_calculations_are_aligned_and_never_look_ahead(self):
        rows = candles([100 + i / 10 + i % 7 for i in range(260)])
        prefix_length = 240
        full, prefix = ClosedSeries(rows, {}), ClosedSeries(rows[:prefix_length], {})
        for name in INDICATORS:
            with self.subTest(name=name):
                arg = argument(name)
                times, values = full.series(arg)
                self.assertEqual(times, [row[0] + MINUTE for row in rows])
                self.assertEqual(len(values), len(rows))
                self.assertIsNotNone(values[prefix_length - 1])
                self.assertEqual(prefix.series(arg)[1], values[:prefix_length])

    def test_connors_ranks_the_current_return_and_resets_a_flat_streak(self):
        source = ClosedSeries(candles([100, 110, 121, 121, 100, 100]), {})
        values = source.series(argument('Connors RSI', rsi_length=1, up_down_length=1, roc_length=2))[1]
        self.assertEqual(values[:3], [None] * 3)
        self.assertEqual(values[3:], [50 / 3, 0, 200 / 3])

    def test_alma_weights_toward_the_configured_end_of_the_window(self):
        source = ClosedSeries(candles([100, 101, 107]), {})
        earlier, middle = math.exp(-2), math.exp(-.5)
        expected = (100 * earlier + 101 * middle + 107) / (earlier + middle + 1)
        _, values = source.series(argument('Arnaud Legoux Moving Average', period=3, offset=1, sigma=3))
        self.assertEqual(values[:2], [None, None])
        self.assertAlmostEqual(values[2], expected)

    def test_cci_normalizes_mean_deviation_and_handles_flat_windows(self):
        source = ClosedSeries(candles([100, 103, 106, 106, 106]), {})
        _, values = source.series(argument('Commodity Channel Index', period=3))
        self.assertEqual(values[:2], [None, None])
        self.assertAlmostEqual(values[2], 100)
        self.assertEqual(values[-1], 0)

    def test_vortex_distinguishes_directional_moves_and_zero_range(self):
        for prices, spread, expected in (
            ([100, 103, 104], 1, (8 / 6, 2 / 6)),
            ([104, 101, 100], 1, (2 / 6, 8 / 6)),
            ([100, 100, 100], 0, (0, 0)),
        ):
            source = ClosedSeries(candles(prices, spread), {})
            for direction, value in zip(('+', '-'), expected):
                with self.subTest(prices=prices, direction=direction):
                    _, values = source.series(argument(f'Vortex ({direction})', period=2))
                    self.assertEqual(values[:2], [None, None])
                    self.assertAlmostEqual(values[2], value)

    def test_relative_volatility_smooths_directions_and_treats_equal_close_as_down(self):
        source = ClosedSeries(candles([100, 102] * 8 + [102]), {})
        values = source.series(argument('Relative Volatility Index', period=3))[1]
        self.assertEqual(values[:15], [None] * 15)
        self.assertAlmostEqual(values[15], 50)
        self.assertAlmostEqual(values[16], 50 * 13 / 15)

    def test_super_smoother_recurrence_on_an_impulse(self):
        source = ClosedSeries(candles([100, 100, 110, 100]), {})
        values = source.series(argument('Ehlers SuperSmoother', period=10))[1]
        self.assertEqual(values[:2], [100, 100])
        self.assertAlmostEqual(values[2], 101.265974008059, places=9)
        self.assertAlmostEqual(values[3], 102.732030017384, places=9)

    def test_ichimoku_uses_historical_values_for_displacements(self):
        source = ClosedSeries(candles(list(range(100, 180))), {})
        span_a = source.series(argument('Ichimoku Leading Span A', conversion_period=2, base_period=4))[1]
        span_b = source.series(argument('Ichimoku Leading Span B', period=4))[1]
        lagging = source.series(argument('Ichimoku Lagging Span', lag_shift=3))[1]
        self.assertEqual(span_a[:29], [None] * 29)
        self.assertEqual(span_b[:29], [None] * 29)
        self.assertEqual(span_a[29], 102)
        self.assertEqual(span_b[29], 101.5)
        self.assertEqual(lagging[:4], [None, None, None, 100])
        self.assertEqual(source.at(argument('Ichimoku Lagging Span', lag_shift=3, shift=1), 5 * MINUTE), 100)

    def test_mean_reversion_and_turtle_bands_on_constant_price_and_range(self):
        source = ClosedSeries(candles([100] * 8), {})
        for band, sign in [('Lower', -1), ('Middle', 0), ('Upper', 1)]:
            with self.subTest(band=band):
                mrc = source.series(argument(f'Mean Reversion Channel ({band})', period=4, k=2))[1]
                self.assertAlmostEqual(mrc[-1], 100 + sign * 4 * math.pi)
                turtle = source.series(argument(f'Turtle Zone ({band})', period=4, inner_amp=2))[1]
                self.assertEqual(turtle[:3], [None] * 3)
                self.assertAlmostEqual(turtle[-1], 100 * (101 / 99) ** (2 * sign))

    def test_rvi_and_turtle_zone_against_veles_solusdt_chart(self):
        path = Path(__file__).with_name('fixtures') / 'solusdt-veles-rvi-turtle-15m.json'
        sample = json.loads(path.read_bytes())
        interval = sample['interval_minutes']
        # The fixture contains the actual aggregated OHLC, including 1,000
        # pre-sample bars. The indicators do not use the volume columns.
        source = ClosedSeries([], {})
        source.bars[interval] = [[sample['start_ms'] + i * interval * MINUTE, *ohlc, 0, 0]
                                 for i, ohlc in enumerate(sample['ohlc'])]
        titles = ('Relative Volatility Index', 'Turtle Zone (Lower)', 'Turtle Zone (Upper)')
        series = [source.series(dict(name=name, tf=interval, method='closed'))[1] for name in titles]
        for index, expected in sample['observed_by_index'].items():
            with self.subTest(index=index):
                rvi, lower, upper = (values[int(index)] for values in series)
                self.assertEqual(round(rvi, 2), expected[0])
                self.assertAlmostEqual(lower, expected[1], delta=0.0006)
                self.assertAlmostEqual(upper, expected[2], delta=0.0006)

    def test_calendar_changes_at_utc_close_and_honors_shifts(self):
        start = int(datetime(2026, 5, 31, 23, 58, tzinfo=timezone.utc).timestamp() * 1000)
        rows = [[start + row[0], *row[1:]] for row in candles([100, 100, 100])]
        source = ClosedSeries(rows, {})
        for name, values in [('Day of the Month', [31, 1, 1]),
                             ('Day of the Week', [7, 1, 1]),
                             ('Hour of the Day', [23, 0, 0])]:
            with self.subTest(name=name):
                self.assertEqual(source.series(argument(name))[1], values)
                self.assertEqual(source.at(argument(name, shift=1), start + 2 * MINUTE), values[0])
        two_minute = dict(argument('Day of the Week'), tf=2)
        self.assertEqual(source.series(two_minute), ([start + 2 * MINUTE], [1]))

    def test_volume_spike_uses_current_bar_and_handles_zero_baseline(self):
        rows = candles([100] * 5)
        for row, volume in zip(rows, [0, 0, 3, 9, 0]):
            row[5] = volume
        source = ClosedSeries(rows, {})
        detector = source.series(argument('Volume Spike Detector', period=2))[1]
        self.assertEqual(detector, [None, None, 2, 1.5, 0])

    def test_moving_averages_have_distinct_weights_and_warmup(self):
        source = ClosedSeries(candles([100, 104, 102, 108, 106]), {})
        for name, settings, warmup, expected in (
            ('Simple Moving Average', dict(period=2), 1, 107),
            ('Weighted Moving Average', dict(period=2), 1, 320 / 3),
            ('Smoothed Moving Average', dict(period=2), 1, 105.5),
            ('Hull Moving Average', dict(period=4), 4, 4843 / 45),
            ('Hull Volume Moving Average', dict(period=4), 4, 5),
            ('Volume Weighted Moving Average', dict(period=2), 1, 962 / 9),
            ('Least Squares Moving Average', dict(period=3, offset=0), 2, 322 / 3),
            ('Least Squares Moving Average', dict(period=3, offset=1), 2, 316 / 3),
        ):
            with self.subTest(name=name, settings=settings):
                _, values = source.series(argument(name, **settings))
                self.assertEqual(values[:warmup], [None] * warmup)
                self.assertIsNotNone(values[warmup])
                self.assertAlmostEqual(values[-1], expected)

        rows = candles([100, 104])
        for row in rows:
            row[5] = 0
        _, values = ClosedSeries(rows, {}).series(argument('Volume Weighted Moving Average', period=2))
        self.assertEqual(values, [None, 104])

    def test_price_bands_and_channels_use_their_own_spreads(self):
        source = ClosedSeries(candles([100, 110, 120]), {})
        for family, expected in (
            ('Bollinger Bands', (105, 115, 125)),
            ('Donchian Channel', (109, 115, 121)),
            ('Keltner Channel', (97.5, 115, 132.5)),
        ):
            for band, price in zip(('Lower', 'Middle', 'Upper'), expected):
                with self.subTest(family=family, band=band):
                    _, values = source.series(argument(f'{family} ({band})', period=2))
                    self.assertIsNone(values[0])
                    self.assertAlmostEqual(values[2], price)
        for name, settings, expected in (
            ('Keltner Channel (Upper)', dict(period=2, atr_period=1), 137),
            ('Bollinger Bands (Width)', dict(period=2), 2000 / 115),
            ('Ichimoku Conversion Line', dict(period=2), 115),
            ('Ichimoku Base Line', dict(period=3), 110),
        ):
            with self.subTest(name=name):
                self.assertAlmostEqual(source.series(argument(name, **settings))[1][2], expected)

    def test_price_changes_and_true_range_use_correct_units(self):
        rows = candles([100, 110, 120])
        rows[-1][1:4] = [115, 121, 115]
        source = ClosedSeries(rows, {})
        for name, settings, expected in (
            ('Rate of Change', dict(period=2), 20),
            ('Price Change (% Open to Close)', {}, 100 / 23),
            ('Average True Range', dict(period=2), 8.75),
            ('Average True Range (%)', dict(period=2), 175 / 24),
        ):
            with self.subTest(name=name):
                self.assertAlmostEqual(source.series(argument(name, **settings))[1][-1], expected)

    def test_volume_ratios_distinguish_current_average_and_previous_median(self):
        rows = candles([100] * 4)
        for row, volume in zip(rows, (1, 2, 9, 3)):
            row[5] = volume
        rows[-1][6] = 321
        source = ClosedSeries(rows, {})
        for name, expected in (
            ('Volume Ratio (SMA)', [None, None, 9 / 4, 9 / 14]),
            ('Volume Ratio (Previous SMA)', [None, None, None, .75]),
            ('Relative Volume (Previous Median)', [None, None, None, 1.5]),
        ):
            with self.subTest(name=name):
                _, values = source.series(argument(name, period=3))
                for value, target in zip(values, expected, strict=True):
                    if target is None:
                        self.assertIsNone(value)
                    else:
                        self.assertAlmostEqual(value, target)
        self.assertEqual(source.series(argument('Nominal Volume'))[1][-1], 321)

    def test_range_and_momentum_oscillators_on_turns_and_flat_prices(self):
        for prices, spread, expected in (
            ([100, 103, 101, 101], 1, (50, 37.5, -50, -100)),
            ([100] * 4, 0, (50, 50, -50, 0)),
        ):
            source = ClosedSeries(candles(prices, spread), {})
            for name, value in zip(
                ('Stochastic (%K)', 'Stochastic (%D)', 'Williams %R', 'Chande Momentum Oscillator'),
                expected,
            ):
                with self.subTest(prices=prices, name=name):
                    settings = dict(period=2)
                    if name == 'Stochastic (%D)':
                        settings['smooth_d'] = 2
                    self.assertAlmostEqual(source.series(argument(name, **settings))[1][-1], value)

    def test_stochastic_rsi_scales_the_rsi_series_before_smoothing(self):
        source = ClosedSeries(candles([100, 102, 101, 103, 102, 104]), {})
        settings = dict(rsi_period=1, stoch_period=2, smooth_k=1)
        self.assertEqual(source.series(argument('Stochastic RSI (%K)', **settings))[1],
                         [None, None, 0, 100, 0, 100])
        self.assertEqual(source.series(argument('Stochastic RSI (%D)', smooth_d=2, **settings))[1],
                         [None, None, None, 50, 50, 50])

    def test_directional_and_price_oscillators_use_the_intended_series(self):
        source = ClosedSeries(candles([100, 103, 103, 101]), {})
        self.assertEqual(source.series(argument('Average Directional Index', period=1, smoothing=2))[1],
                         [None, None, 50, 75])
        source = ClosedSeries(candles(list(range(100, 134))), {})
        self.assertEqual(source.series(argument('Awesome Oscillator'))[1], [None] * 33 + [14.5])
        source = ClosedSeries(candles([100, 102, 101, 103]), {})
        for name, settings, expected in (
            ('MACD', dict(fast=1, slow=2), 2 / 3),
            ('MACD (Signal)', dict(fast=1, slow=2, period=2), 11 / 18),
        ):
            with self.subTest(name=name):
                self.assertAlmostEqual(source.series(argument(name, **settings))[1][-1], expected)

    def test_chaikin_and_balance_of_power_use_volume_and_open_respectively(self):
        rows = candles([100] * 3)
        rows[0][1:4] = [99, 100, 98]
        rows[1][1:4] = [101, 102, 100]
        rows[2][1:4] = [100, 100, 100]
        source = ClosedSeries(rows, {})
        self.assertEqual(source.series(argument('Balance of Power'))[1], [.5, -.5, 0])
        line = source.series(argument('Chaikin Oscillator', fast=1, slow=2))[1]
        self.assertEqual(line[:2], [None, -1])
        self.assertAlmostEqual(line[2], -1 / 3)

    def test_supertrend_matches_archived_reversal_example(self):
        rows = candles([100] * 12 + [110, 110, 90, 90])
        values = ClosedSeries(rows, {}).series(argument('SuperTrend', period=10, k=3))[1]
        self.assertEqual(values[:9], [None] * 9)
        self.assertEqual(values[9:12], [106] * 3)
        self.assertAlmostEqual(values[12], 101.3)
        self.assertLess(values[13], rows[13][4])
        self.assertGreater(values[14], rows[14][4])

    def test_rejects_invalid_parameters_and_unsupported_names(self):
        source = ClosedSeries(candles([100] * 30), {})
        for arg in (argument('SuperTrend', k=0), argument('Stochastic (%D)', smooth_d=-1),
                    argument('Least Squares Moving Average', period=1),
                    argument('Bollinger Bands (Width)', multiplier=2),
                    argument('Connors RSI', roc_length=0), argument('Ichimoku Lagging Span', lag_shift=-1),
                    argument('Turtle Zone (Lower)', inner_amp=0), argument('Unknown indicator')):
            with self.subTest(arg=arg), self.assertRaises(ValueError):
                source.series(arg)

    def test_cli_executes_supertrend_exit_from_json(self):
        rows = candles([100] * 220 + [110, 110, 90, 90])
        market = dict(symbol='FIXTUREUSDT', contractType='LinearPerpetual', settleCoin='USDT')
        instrument = dict(market, priceFilter={'tickSize': '.01'},
                          lotSizeFilter={'qtyStep': '.01', 'minOrderQty': '.01'})
        close = argument('Candle', source='CLOSE')
        entry = [condition(close, 'cross_up', dict(name='Constant', value=105))]
        entry.extend(condition(argument(name), 'gt', dict(name='Constant', value=-1e6))
                     for name in REMAINING_CATALOGUE)
        with TemporaryDirectory() as directory:
            root = Path(directory)

            def save(name, value):
                payload = json.dumps(value).encode('utf-8')
                (root / name).write_bytes(payload)
                return dict(path=name, sha256=hashlib.sha256(payload).hexdigest())

            config = dict(
                schema_version=1, market=market,
                period=dict(start_ms=219 * MINUTE, end_ms=len(rows) * MINUTE),
                data=dict(instrument=save('instrument.json', [instrument]),
                          source_interval_minutes=1, trade=[save('trade.json', rows)],
                          mark=[save('mark.json', [row[:5] for row in rows])], funding=[], warm={}),
                engine=dict(deposit_usdt=20, leverage=5, side=1, mode='SIMPLE', offsets=[0], weights=[1],
                            maker_fee=0, taker_fee=0, slippage=0, reinvest=0, exit='signal',
                            pnl=None, stop=None),
                execution=dict(allow_entry_on_exit_bar=False),
                strategy=dict(evaluation_schedule='union_closes',
                              entry_groups=[entry],
                              exit_groups=[[condition(close, 'cross_down', argument('SuperTrend', period=10, k=3))]]),
                service_fee_model=dict(monthly_cap_usdt=0, positive_gross_share=0),
            )
            save('config.json', config)
            output = root / 'output'
            completed = subprocess.run(
                [sys.executable, '-B', '-m', 'simulator.run', '--config', str(root / 'config.json'),
                 '--out', str(output)], capture_output=True, text=True,
                cwd=Path(__file__).resolve().parents[2],
            )
            self.assertEqual(completed.returncode, 0, completed.stderr)
            report = json.loads((output / 'results.json').read_bytes())
            result, = report['results']
            self.assertEqual(result['closed'], 1)
            self.assertEqual(result['open_count'], 0)
            self.assertIn('SIGNAL', (output / 'configured-trades.csv').read_text(encoding='utf-8'))
