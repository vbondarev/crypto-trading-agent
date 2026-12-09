"""Closed-candle models ported from the XRPUSDT and SOLUSDT research scripts.

Lengths are in bars. Percent outputs use percentage points, including Bollinger
width, ATR (%) and ROC. These calculations have no verified Veles parity.
"""
from datetime import datetime, timezone
from functools import partial
import math
from operator import attrgetter, methodcaller
from statistics import fmean, median, pstdev

from .indicators import MINUTE, ema, macd_line, macd_signal, rsi


def rolling(values, period, operation):
    result = [None] * len(values)
    for end in range(period, len(values) + 1):
        window = values[end-period:end]
        if None not in window:
            result[end - 1] = operation(window)
    return result


def wilder(values, period):
    result = [None] * len(values)
    seed = []
    smoothed = None
    for index, value in enumerate(values):
        if value is None:
            continue
        if smoothed is None:
            seed.append(value)
            if len(seed) != period:
                continue
            smoothed = fmean(seed)
        else:
            smoothed += (value - smoothed) / period
        result[index] = smoothed
    return result


def wma(values, period):
    total_weight = period * (period + 1) / 2
    return rolling(values, period,
                   lambda window: sum(i * x for i, x in enumerate(window, 1)) / total_weight)


def hull(values, period):
    short = wma(values, max(1, period // 2))
    long = wma(values, period)
    difference = [2 * a - b if b is not None else None for a, b in zip(short, long)]
    return wma(difference, math.isqrt(period))


def alma(values, period, offset, sigma):
    center = offset * (period - 1)
    width = period / sigma
    weights = [math.exp(-0.5 * ((i - center) / width) ** 2) for i in range(period)]
    total = sum(weights)
    if not total:
        raise ValueError('ALMA weights underflow')
    return rolling(values, period, lambda window: sum(a * b for a, b in zip(window, weights)) / total)


def lsma(values, period, offset):
    center = (period - 1) / 2
    weights = [i - center for i in range(period)]
    variance = sum(w * w for w in weights)

    def regression(window):
        slope = sum(w * v for w, v in zip(weights, window)) / variance
        return fmean(window) + slope * (center - offset)

    return rolling(values, period, regression)


def true_ranges(bars):
    ranges = [bars[0][2] - bars[0][3]]
    for previous, current in zip(bars, bars[1:]):
        high, low = current[2:4]
        close = previous[4]
        ranges.append(max(high - low, abs(high - close), abs(low - close)))
    return ranges


def atr(bars, period, *, percentage=False):
    values = wilder(true_ranges(bars), period)
    if percentage:
        return [None if v is None else 100 * v / bar[4] for bar, v in zip(bars, values)]
    return values


def supertrend(bars, period, k):
    values = [None] * len(bars)
    upper = lower = None
    rising = False
    for i, (bar, spread) in enumerate(zip(bars, atr(bars, period))):
        if spread is None:
            continue
        center = (bar[2] + bar[3]) / 2
        base_upper, base_lower = center + k * spread, center - k * spread
        if upper is None:
            upper, lower = base_upper, base_lower
        else:
            previous_close = bars[i - 1][4]
            if base_upper < upper or previous_close > upper:
                upper = base_upper
            if base_lower > lower or previous_close < lower:
                lower = base_lower
            rising = bar[4] >= lower if rising else bar[4] > upper
        values[i] = lower if rising else upper
    return values


def band_value(lower, center, upper, band):
    if band == 'width':
        return 100 * (upper - lower) / center
    return {'lower': lower, 'middle': center, 'upper': upper}[band]


def bollinger(values, period, k, *, band):
    def value(window):
        center = fmean(window)
        spread = k * pstdev(window)
        return band_value(center - spread, center, center + spread, band)

    return rolling(values, period, value)


def donchian(bars, period, *, band):
    def value(window):
        low = min(bar[3] for bar in window)
        high = max(bar[2] for bar in window)
        return band_value(low, (low + high) / 2, high, band)

    return rolling(bars, period, value)


def keltner(bars, close, period, k, atr_period, *, band):
    centers = ema(close, period)
    if band == 'middle':
        return centers
    spreads = atr(bars, atr_period if atr_period is not None else period)
    return [None if center is None or spread is None
            else band_value(center - k * spread, center, center + k * spread, band)
            for center, spread in zip(centers, spreads)]


def oscillator_range(values, lows, highs, period, *, fallback=50):
    lower, upper = rolling(lows, period, min), rolling(highs, period, max)
    return [None if low is None or high is None else
            (100 * (value - low) / (high - low) if high > low else fallback)
            for value, low, high in zip(values, lower, upper)]


def stochastic(bars, close, period, smooth_k, smooth_d):
    highs = [bar[2] for bar in bars]
    lows = [bar[3] for bar in bars]
    raw = oscillator_range(close, lows, highs, period)
    line = rolling(raw, smooth_k, fmean)
    return line if smooth_d is None else rolling(line, smooth_d, fmean)


def stochastic_rsi(close, rsi_period, stoch_period, smooth_k, smooth_d):
    values = rsi(close, rsi_period)
    raw = oscillator_range(values, values, values, stoch_period)
    line = rolling(raw, smooth_k, fmean)
    return line if smooth_d is None else rolling(line, smooth_d, fmean)


def cci(bars, period):
    typical = [(bar[2] + bar[3] + bar[4]) / 3 for bar in bars]

    def value(window):
        mean = fmean(window)
        deviation = fmean(abs(x - mean) for x in window)
        return (window[-1] - mean) / (0.015 * deviation) if deviation else 0.0

    return rolling(typical, period, value)


def cmo(close, period):
    return [None] + rolling([b - a for a, b in zip(close, close[1:])], period,
                            lambda changes: 100 * sum(changes) / sum(map(abs, changes))
                            if any(changes) else 0.0)


def awesome(bars):
    midpoints = [(bar[2] + bar[3]) / 2 for bar in bars]
    fast, slow = rolling(midpoints, 5, fmean), rolling(midpoints, 34, fmean)
    return [None if b is None else a - b for a, b in zip(fast, slow)]


def adx(bars, period, smoothing):
    positive, negative = [], []
    for a, b in zip(bars, bars[1:]):
        up, down = b[2] - a[2], a[3] - b[3]
        positive.append(up if up > down and up > 0 else 0.0)
        negative.append(down if down > up and down > 0 else 0.0)
    pos, neg = wilder(positive, period), wilder(negative, period)
    # The same smoothed true range divides both directional components and cancels in DX.
    dx = [None if a is None else (100 * abs(a - b) / (a + b) if a + b else 0.0)
          for a, b in zip(pos, neg)]
    return [None] + wilder(dx, smoothing)


def vortex(bars, period, *, positive):
    a, b = (2, 3) if positive else (3, 2)
    moves = [abs(current[a] - previous[b]) for previous, current in zip(bars, bars[1:])]
    numerator = rolling(moves, period, sum)
    denominator = rolling(true_ranges(bars)[1:], period, sum)
    return [None] + [None if n is None else (n / d if d else 0.0)
                    for n, d in zip(numerator, denominator)]


def vwma(bars, close, period):
    volume = [bar[5] for bar in bars]
    turnover = rolling([c * v for c, v in zip(close, volume)], period, sum)
    total = rolling(volume, period, sum)
    return [None if t is None else (t / v if v else c) for c, t, v in zip(close, turnover, total)]


def chaikin(bars, fast, slow):
    accumulated = 0.0
    line = []
    for _, _, high, low, close, volume, _ in bars:
        if high > low:
            accumulated += (2 * close - high - low) / (high - low) * volume
        line.append(accumulated)
    return macd_line(line, fast, slow)


def volume_ratio(bars, period, *, previous=False, use_median=False):
    volume = [bar[5] for bar in bars]
    baseline = rolling(volume, period, median if use_median else fmean)
    if previous:
        baseline = [None, *baseline[:-1]]
    return [v / b if b else None for v, b in zip(volume, baseline)]


def williams(bars, close, period):
    highs, lows = [bar[2] for bar in bars], [bar[3] for bar in bars]
    return [None if value is None else value - 100
            for value in oscillator_range(close, lows, highs, period)]


def connors_rsi(close, rsi_length, up_down_length, roc_length):
    streaks = [0]
    returns = []
    for previous, current in zip(close, close[1:]):
        last = streaks[-1]
        if current > previous:
            streaks.append(max(last, 0) + 1)
        elif current < previous:
            streaks.append(min(last, 0) - 1)
        else:
            streaks.append(0)
        returns.append(current / previous - 1)
    # Rank the current one-bar return against the preceding window.
    ranks = [None] + rolling(returns, roc_length + 1,
                             lambda window: 100 * sum(x < window[-1] for x in window[:-1]) / roc_length)
    price_rsi, streak_rsi = rsi(close, rsi_length), rsi(streaks, up_down_length)
    return [None if None in (a, b, rank) else (a + b + rank) / 3
            for a, b, rank in zip(price_rsi, streak_rsi, ranks)]


def relative_volatility(close, period):
    """Directional close standard deviation smoothed by EMA(14)."""
    deviation = rolling(close, period, pstdev)
    first = min(len(close), max(1, period - 1))
    up, down = [], []
    for index in range(first, len(close)):
        rising = close[index] > close[index - 1]
        up.append(deviation[index] if rising else 0.0)
        down.append(0.0 if rising else deviation[index])
    return [None] * first + [
        100 * a / (a + b) if a is not None and a + b else None
        for a, b in zip(ema(up, 14), ema(down, 14))]


def super_smoother(values, period):
    angle = math.sqrt(2) * math.pi / period
    decay = math.exp(-angle)
    feedback1 = 2 * decay * math.cos(angle)
    feedback2 = -decay ** 2
    weight = 1 - feedback1 - feedback2
    output = list(values[:2])
    for previous, current in zip(values[1:], values[2:]):
        output.append(weight * (previous + current) / 2
                      + feedback1 * output[-1] + feedback2 * output[-2])
    return output


def delayed(values, bars):
    return [None] * min(bars, len(values)) + values[:max(0, len(values) - bars)]


def ichimoku_span_a(bars, conversion_period, base_period):
    conversion = donchian(bars, conversion_period, band='middle')
    base = donchian(bars, base_period, band='middle')
    raw = [None if a is None or b is None else (a + b) / 2 for a, b in zip(conversion, base)]
    # At a bar's close the visible cloud was calculated 26 bars ago.
    return delayed(raw, 26)


def mean_reversion_channel(bars, period, k, *, band):
    typical = [(high + low + close) / 3 for _, _, high, low, close, _, _ in bars]
    center = super_smoother(typical, period)
    if band == 'middle':
        return center
    width = super_smoother(true_ranges(bars), period)
    direction = -1 if band == 'lower' else 1
    return [value + direction * math.pi * k * spread for value, spread in zip(center, width)]


def turtle_zone(bars, period, inner_amp, *, band):
    """Inner zone around a SuperSmoother of log(HLC3), widened by smoothed log true range."""
    log_prices = [(t, o, math.log(h), math.log(l), math.log(c)) for t, o, h, l, c, _, _ in bars]
    log_typical = [math.log((h + l + c) / 3) for _, _, h, l, c, _, _ in bars]
    center = super_smoother(log_typical, period)
    width = super_smoother(true_ranges(log_prices), period)
    direction = {'lower': -1, 'middle': 0, 'upper': 1}[band]
    start = min(len(bars), period - 1)
    return [None] * start + [
        math.exp(value + direction * inner_amp * spread)
        for value, spread in zip(center[start:], width[start:])]


def calendar_values(bars, tf, *, field):
    return [field(datetime.fromtimestamp((bar[0] + tf * MINUTE) / 1000, timezone.utc))
            for bar in bars]


_CALENDAR_FIELDS = {
    'Day of the Month': attrgetter('day'),
    'Day of the Week': methodcaller('isoweekday'),
    'Hour of the Day': attrgetter('hour'),
}


# The argument names follow the observed catalogue where applicable. Defaults
# here select the local model. They do not assert platform equivalence.
INDICATORS = {
    'Average True Range': (lambda b, c, **p: atr(b, **p), dict(period=14)),
    'Average True Range (%)': (lambda b, c, **p: atr(b, **p, percentage=True), dict(period=14)),
    'SuperTrend': (lambda b, c, **p: supertrend(b, **p), dict(period=10, k=3)),
    'Average Directional Index': (lambda b, c, **p: adx(b, **p), dict(period=14, smoothing=14)),
    'Vortex (+)': (lambda b, c, **p: vortex(b, **p, positive=True), dict(period=14)),
    'Vortex (-)': (lambda b, c, **p: vortex(b, **p, positive=False), dict(period=14)),
    'Simple Moving Average': (lambda b, c, period: rolling(c, period, fmean), dict(period=9)),
    'Weighted Moving Average': (lambda b, c, period: wma(c, period), dict(period=9)),
    'Smoothed Moving Average': (lambda b, c, period: wilder(c, period), dict(period=7)),
    'Hull Moving Average': (lambda b, c, period: hull(c, period), dict(period=9)),
    'Hull Volume Moving Average': (lambda b, c, period: hull([r[5] for r in b], period), dict(period=9)),
    'Volume Weighted Moving Average': (vwma, dict(period=20)),
    'Arnaud Legoux Moving Average': (lambda b, c, **p: alma(c, **p), dict(period=9, offset=0.85, sigma=6)),
    'Least Squares Moving Average': (lambda b, c, **p: lsma(c, **p), dict(period=25, offset=0)),
    'Ichimoku Conversion Line': (lambda b, c, period: donchian(b, period, band='middle'), dict(period=9)),
    'Ichimoku Base Line': (lambda b, c, period: donchian(b, period, band='middle'), dict(period=26)),
    'Commodity Channel Index': (lambda b, c, period: cci(b, period), dict(period=20)),
    'Chande Momentum Oscillator': (lambda b, c, period: cmo(c, period), dict(period=9)),
    'Williams %R': (williams, dict(period=14)),
    'Awesome Oscillator': (lambda b, c: awesome(b), {}),
    'Balance of Power': (lambda b, c: [(r[4] - r[1]) / (r[2] - r[3]) if r[2] > r[3] else 0.0 for r in b], {}),
    'Chaikin Oscillator': (lambda b, c, **p: chaikin(b, **p), dict(fast=3, slow=10)),
    'MACD': (lambda b, c, **p: macd_line(c, **p), dict(fast=12, slow=26)),
    'MACD (Signal)': (lambda b, c, fast, slow, period: macd_signal(macd_line(c, fast, slow), period),
                      dict(fast=12, slow=26, period=9)),
    'Stochastic (%K)': (partial(stochastic, smooth_d=None), dict(period=14, smooth_k=1)),
    'Stochastic (%D)': (stochastic, dict(period=14, smooth_k=1, smooth_d=3)),
    'Stochastic RSI (%K)': (lambda b, c, **p: stochastic_rsi(c, **p, smooth_d=None),
                           dict(rsi_period=14, stoch_period=14, smooth_k=3)),
    'Stochastic RSI (%D)': (lambda b, c, **p: stochastic_rsi(c, **p),
                           dict(rsi_period=14, stoch_period=14, smooth_k=3, smooth_d=3)),
    'Rate of Change': (lambda b, c, period: [None] * min(period, len(c))
                       + [100 * (x / y - 1) for x, y in zip(c[period:], c)], dict(period=9)),
    'Price Change (% Open to Close)': (lambda b, c: [100 * (r[4] / r[1] - 1) for r in b], {}),
    'Nominal Volume': (lambda b, c: [r[6] for r in b], {}),
    'Volume Ratio (SMA)': (lambda b, c, period: volume_ratio(b, period), dict(period=21)),
    'Volume Ratio (Previous SMA)': (lambda b, c, period: volume_ratio(b, period, previous=True), dict(period=21)),
    'Relative Volume (Previous Median)': (lambda b, c, period: volume_ratio(b, period, previous=True, use_median=True),
                                         dict(period=20)),
    'Volume Spike Detector': (lambda b, c, period: volume_ratio(b, period), dict(period=21)),
    'Connors RSI': (lambda b, c, **p: connors_rsi(c, **p), dict(rsi_length=3, up_down_length=2, roc_length=100)),
    'Relative Volatility Index': (lambda b, c, period: relative_volatility(c, period), dict(period=10)),
    'Ehlers SuperSmoother': (lambda b, c, period: super_smoother(c, period), dict(period=10)),
    'Ichimoku Leading Span A': (lambda b, c, **p: ichimoku_span_a(b, **p),
                                 dict(conversion_period=9, base_period=26)),
    'Ichimoku Leading Span B': (lambda b, c, period: delayed(donchian(b, period, band='middle'), 26),
                                 dict(period=52)),
    # A numeric lag in the replay. The chart's back-plotted current close must
    # never be exposed at the earlier historical timestamp.
    'Ichimoku Lagging Span': (lambda b, c, lag_shift: delayed(c, lag_shift), dict(lag_shift=26)),
    **{name: (partial(calendar_values, field=field), {}) for name, field in _CALENDAR_FIELDS.items()},
}

for label in ('Lower', 'Middle', 'Upper'):
    band = label.lower()
    INDICATORS[f'Bollinger Bands ({label})'] = (
        lambda b, c, period, k, band=band: bollinger(c, period, k, band=band), dict(period=20, k=2))
    INDICATORS[f'Donchian Channel ({label})'] = (
        lambda b, c, period, band=band: donchian(b, period, band=band), dict(period=20))
    INDICATORS[f'Keltner Channel ({label})'] = (
        partial(keltner, band=band), dict(period=20, k=2, atr_period=None))
    INDICATORS[f'Mean Reversion Channel ({label})'] = (
        lambda b, c, period, k, band=band: mean_reversion_channel(b, period, k, band=band),
        dict(period=200, k=2.415))
    INDICATORS[f'Turtle Zone ({label})'] = (
        lambda b, c, period, inner_amp, band=band: turtle_zone(b, period, inner_amp, band=band),
        dict(period=200, inner_amp=5.6))

INDICATORS['Bollinger Bands (Width)'] = (
    lambda b, c, **p: bollinger(c, **p, band='width'), dict(period=20, k=2))


def calculate(arg, bars, close):
    name = arg['name']
    if name not in INDICATORS:
        raise ValueError('Unsupported indicator: ' + name)
    calculation, defaults = INDICATORS[name]
    unknown = arg.keys() - defaults.keys() - {'name', 'tf', 'method', 'shift'}
    if unknown:
        raise ValueError(f'Unknown {name} parameter: {min(unknown)}')
    options = {key: arg.get(key, default) for key, default in defaults.items()}
    for key, value in options.items():
        if key in ('k', 'sigma', 'offset', 'inner_amp'):
            valid = type(value) in (int, float) and math.isfinite(value)
            if valid and key == 'offset':
                valid = (0 <= value <= 1 if name == 'Arnaud Legoux Moving Average'
                         else type(value) is int and value >= 0)
            else:
                valid = valid and value > 0
        else:
            valid = type(value) is int and value > 0
            if key == 'atr_period' and value is None:
                valid = True
            if name == 'Least Squares Moving Average' and key == 'period':
                valid = valid and value >= 2
        if not valid:
            raise ValueError(f'Invalid {name} parameter: {key}')
    if name in _CALENDAR_FIELDS:
        return calculation(bars, arg['tf'])
    return calculation(bars, close, **options)
