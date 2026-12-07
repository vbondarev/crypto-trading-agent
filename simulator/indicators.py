"""Coin-independent closed OHLCV calculations with explicit parameters."""
from datetime import datetime, timezone
from decimal import Decimal
from operator import itemgetter

MINUTE = 60000
_HIGH = itemgetter(2)
_LOW = itemgetter(3)
_VOLUME = itemgetter(5)
_TURNOVER = itemgetter(6)


def validate_window(start, end):
    if (type(start) is not int or type(end) is not int
            or start >= end or start % MINUTE or end % MINUTE):
        raise ValueError('Expected an ordered, minute-aligned replay window')


def iso(t):
    return datetime.fromtimestamp(t / 1000, timezone.utc).isoformat()


def aggregate(rows, minutes, source_minutes=1):
    """Keep only complete, contiguous, UTC-aligned buckets; retain volume."""
    if minutes <= 0 or minutes % source_minutes:
        raise ValueError('Target interval must be a multiple of source interval')
    width = minutes * MINUTE
    source_width = source_minutes * MINUTE
    bucket_size = minutes // source_minutes
    result, bucket = [], []
    bucket_end = previous = None
    for row in rows:
        timestamp = row[0]
        if previous is not None and timestamp <= previous:
            raise ValueError('Rows must be strictly chronological')
        if bucket and timestamp < bucket_end:
            if timestamp - previous == source_width:
                bucket.append(row)
            else:
                bucket.clear()
        else:
            if bucket and len(bucket) == bucket_size:
                result.append(_ohlcv(bucket))
            bucket = []
            if timestamp % width == 0:
                bucket.append(row)
                bucket_end = timestamp + width
        previous = timestamp

    if bucket and len(bucket) == bucket_size:
        result.append(_ohlcv(bucket))
    return result


def _ohlcv(bucket):
    # Keep built-in summation in input order for exact volume and turnover parity.
    return [bucket[0][0], bucket[0][1], max(map(_HIGH, bucket)),
            min(map(_LOW, bucket)), bucket[-1][4], sum(map(_VOLUME, bucket)),
            sum(map(_TURNOVER, bucket))]


def ema(values, period):
    out = [None] * len(values)
    if len(values) < period:
        return out
    value = sum(values[:period]) / period
    out[period - 1] = value
    for i in range(period, len(values)):
        value += 2 / (period + 1) * (values[i] - value)
        out[i] = value
    return out


def rsi(values, period):
    out = [None] * len(values)
    if len(values) <= period:
        return out
    delta = [b - a for a, b in zip(values, values[1:])]
    gain = sum(max(d, 0) for d in delta[:period]) / period
    loss = sum(max(-d, 0) for d in delta[:period]) / period
    for i in range(period, len(values)):
        if i > period:
            gain += (max(delta[i - 1], 0) - gain) / period
            loss += (max(-delta[i - 1], 0) - loss) / period
        out[i] = 100 * gain / (gain + loss) if gain + loss else 50.
    return out


def mfi(bars, period):
    out = [None] * len(bars)
    # Compare decimal HLC sums so binary rounding cannot turn equal typical prices into a move.
    price_totals = [sum(Decimal(str(price)) for price in bar[2:5]) for bar in bars]
    pos, neg = [0.], [0.]
    for i in range(1, len(bars)):
        high, low, close, volume = bars[i][2:6]
        money = (high + low + close) / 3 * volume
        pos.append(money if price_totals[i] > price_totals[i - 1] else 0.)
        neg.append(money if price_totals[i] < price_totals[i - 1] else 0.)
    for i in range(period - 1, len(bars)):
        a, b = sum(pos[i-period+1:i+1]), sum(neg[i-period+1:i+1])
        out[i] = 100 * a / (a + b) if a + b else 50.
    return out


def macd_line(close, fast, slow):
    a, b = ema(close, fast), ema(close, slow)
    return [None if x is None or y is None else x-y for x, y in zip(a, b)]


def macd_signal(line, signal):
    first = next((i for i, v in enumerate(line) if v is not None), len(line))
    return [None] * first + ema(line[first:], signal)


def macd_trend(close, fast, slow, signal):
    line = macd_line(close, fast, slow)
    sig = macd_signal(line, signal)
    return [None if x is None or y is None else x-y for x, y in zip(line, sig)]


def psar(bars, start, increment, maximum):
    """Preserve the previous simulator's reversal-before-bounds convention."""
    out = [None] * len(bars)
    if len(bars) < 2:
        return out
    up = bars[1][4] > bars[0][4]
    value = bars[0][3] if up else bars[0][2]
    extreme = bars[1][2] if up else bars[1][3]
    acceleration = start
    for i in range(1, len(bars)):
        r = bars[i]
        first = i == 1
        value += acceleration * (extreme-value)
        if up and value > r[3]:
            up, value, extreme, acceleration = False, max(r[2], extreme), r[3], start
            first = True
        elif not up and value < r[2]:
            up, value, extreme, acceleration = True, min(r[3], extreme), r[2], start
            first = True
        if not first:
            if up and r[2] > extreme:
                extreme, acceleration = r[2], min(maximum, acceleration+increment)
            elif not up and r[3] < extreme:
                extreme, acceleration = r[3], min(maximum, acceleration+increment)
        if up:
            value = min(value, bars[i-1][3], bars[max(0, i-2)][3])
        else:
            value = max(value, bars[i-1][2], bars[max(0, i-2)][2])
        out[i] = value
    return out
