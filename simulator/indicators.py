"""Coin-independent closed OHLCV calculations with explicit parameters."""
from datetime import datetime, timezone

MINUTE = 60000


def iso(t):
    return datetime.fromtimestamp(t / 1000, timezone.utc).isoformat()


def aggregate(rows, minutes, source_minutes=1):
    """Keep only complete, contiguous, UTC-aligned buckets; retain volume."""
    width = minutes * MINUTE
    if minutes <= 0 or minutes % source_minutes:
        raise ValueError('Target interval must be a multiple of source interval')
    result, bucket = [], []
    previous = None
    for row in rows:
        if previous is not None and row[0] <= previous:
            raise ValueError('Rows must be strictly chronological')
        previous = row[0]
        start = row[0] // width * width
        if bucket and start != bucket[0][0] // width * width:
            finish_bucket(bucket, result, minutes, source_minutes)
            bucket = []
        bucket.append(row)
    if bucket:
        finish_bucket(bucket, result, minutes, source_minutes)
    return result


def finish_bucket(bucket, result, minutes, source_minutes):
    width = minutes * MINUTE
    if len(bucket) != minutes // source_minutes or bucket[0][0] % width:
        return
    if any(b[0] - a[0] != source_minutes * MINUTE for a, b in zip(bucket, bucket[1:])):
        return
    result.append([bucket[0][0], bucket[0][1], max(b[2] for b in bucket),
                   min(b[3] for b in bucket), bucket[-1][4],
                   sum(b[5] for b in bucket), sum(b[6] for b in bucket)])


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
    typical = [(b[2] + b[3] + b[4]) / 3 for b in bars]
    pos, neg = [0.], [0.]
    for i in range(1, len(bars)):
        money = typical[i] * bars[i][5]
        pos.append(money if typical[i] > typical[i - 1] else 0.)
        neg.append(money if typical[i] < typical[i - 1] else 0.)
    for i in range(period - 1, len(bars)):
        a, b = sum(pos[i-period+1:i+1]), sum(neg[i-period+1:i+1])
        out[i] = 100 * a / (a + b) if a + b else 50.
    return out


def macd_trend(close, fast, slow, signal):
    a, b = ema(close, fast), ema(close, slow)
    line = [None if x is None or y is None else x-y for x, y in zip(a, b)]
    first = next((i for i, v in enumerate(line) if v is not None), len(line))
    sig = [None] * first + ema(line[first:], signal)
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
