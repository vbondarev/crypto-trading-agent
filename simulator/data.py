"""Read immutable public Bybit caches referenced by a configuration; no network."""
import hashlib
import json
import math
from decimal import Decimal, InvalidOperation
from pathlib import Path
from .indicators import MINUTE, aggregate, validate_window
from .validated_candles import cache_location, read_cache, write_cache


def _check_source_digest(path, digest, spec, evidence):
    if digest != spec['sha256']:
        raise ValueError('Input hash mismatch: '+str(path))
    evidence[str(path)] = digest


def _verify_sources(specs, directory, evidence):
    for spec in specs:
        path = (directory / spec['path']).resolve()
        with path.open('rb') as handle:
            digest = hashlib.file_digest(handle, 'sha256').hexdigest()
        _check_source_digest(path, digest, spec, evidence)


def read_source(spec, directory, evidence, *, market=None):
    path = (directory / spec['path']).resolve()
    payload = path.read_bytes()
    _check_source_digest(path, hashlib.sha256(payload).hexdigest(), spec, evidence)
    obj = json.loads(payload)
    if isinstance(obj, dict):
        if obj.get('retCode') != 0:
            raise ValueError('Invalid cached API response: '+str(path))
        result = obj['result']
        if market is not None:
            expected = {'symbol': market['symbol'], 'category': 'linear'}
            for key, value in expected.items():
                if key in result and result[key] != value:
                    raise ValueError(f'Market metadata mismatch ({key}): {path}')
        return result['list']
    return obj


def read_bars(specs, directory, evidence, columns, *, market=None):
    merged = {}
    for spec in specs:
        for raw in read_source(spec, directory, evidence, market=market):
            row = [int(raw[0]), *map(float, raw[1:columns])]
            t, o, h, l, c = row[:5]
            if len(row) != columns or t % MINUTE or not all(math.isfinite(v) for v in row):
                raise ValueError('Malformed candle')
            if not 0 < l <= min(o, c) <= max(o, c) <= h:
                raise ValueError('Invalid OHLC candle')
            if columns == 7 and min(row[5:]) < 0:
                raise ValueError('Negative volume')
            if t in merged and merged[t] != row:
                raise ValueError('Conflicting candle at '+str(t))
            merged[t] = row
    return sorted(merged.values())


def check_continuity(rows, interval):
    if not rows or any(b[0]-a[0] != interval*MINUTE for a,b in zip(rows,rows[1:])):
        raise ValueError('Missing or discontinuous candles')


def load_trade_ticks(config, directory, rows, evidence):
    """Validate optional complete minutes from the public trade archive."""
    specs = config.get('data', {}).get('trade_ticks', ())
    if not specs:
        return {}
    market = config['market']
    start, end = config['period']['start_ms'], config['period']['end_ms']
    candles = {row[0]: row for row in rows if start <= row[0] < end}
    verified = {}
    for spec in specs:
        minute = spec['minute_ms']
        if type(minute) is not int or minute not in candles or minute in verified:
            raise ValueError(f'Invalid or duplicate trade tick minute: {minute}')
        start_second = Decimal(minute) / 1000
        ticks = []
        volume = Decimal(0)
        for raw_stamp, symbol, raw_price, raw_quantity in read_source(spec, directory, evidence, market=market):
            try:
                stamp = Decimal(str(raw_stamp))
                price = Decimal(str(raw_price))
                quantity = Decimal(str(raw_quantity))
            except InvalidOperation as exc:
                raise ValueError(f'Invalid number in trade tick minute: {minute}') from exc
            if (symbol != market['symbol'] or not stamp.is_finite() or not start_second <= stamp < start_second + 60
                    or (ticks and stamp < ticks[-1][0])):
                raise ValueError(f'Invalid market or timestamp in trade tick minute: {minute}')
            if not price.is_finite() or not quantity.is_finite() or price <= 0 or quantity <= 0:
                raise ValueError(f'Invalid price or quantity in trade tick minute: {minute}')
            ticks.append((stamp, price))
            volume += quantity
        # The first trade can differ from the API open, which can carry the prior close.
        prices = [price for _, price in ticks]
        expected = tuple(Decimal(str(value)) for value in candles[minute][2:6])
        if not prices or (max(prices), min(prices), prices[-1], volume) != expected:
            raise ValueError(f'Trade ticks do not match candle high, low, close and volume: {minute}')
        verified[minute] = tuple(ticks)
    return verified


def funding_coverage(funding, instrument, start, end):
    interval = instrument.get('fundingInterval')
    observed = {stamp for stamp in funding if start <= stamp < end}
    if interval is None or int(interval) <= 0:
        return {'status': 'UNVERIFIED', 'observed': len(observed)}
    cadence = int(interval) * MINUTE
    expected = set(range(-(-start // cadence) * cadence, end, cadence))
    return {'status': 'COMPLETE' if expected == observed else 'INCOMPLETE',
            'observed': len(observed), 'expected': len(expected),
            'missing': len(expected-observed), 'off_cadence': len(observed-expected)}


def load_data(config, directory):
    ds, evidence = config['data'], {}
    start, end = config['period']['start_ms'], config['period']['end_ms']
    validate_window(start, end)
    market = config['market']
    item = read_source(ds['instrument'], directory, evidence, market=market)[0]
    for key in ('symbol','contractType','settleCoin'):
        if item[key] != market[key]:
            raise ValueError('Instrument identity mismatch: '+key)
    if market['contractType'] != 'LinearPerpetual' or ds['source_interval_minutes'] != 1:
        raise ValueError('Only linear perpetuals and 1-minute source bars are supported')
    path, key = cache_location(directory, ds['trade'], ds['mark'], market)
    cached = read_cache(path, key)
    if cached is None:
        rows = read_bars(ds['trade'], directory, evidence, 7, market=market)
        marks = read_bars(ds['mark'], directory, evidence, 5, market=market)
        check_continuity(rows, 1)
        check_continuity(marks, 1)
        if [r[0] for r in rows] != [r[0] for r in marks]:
            raise ValueError('Trade and Mark timelines differ')
    else:
        _verify_sources(ds['trade'], directory, evidence)
        _verify_sources(ds['mark'], directory, evidence)
        rows, marks = cached
    full_rows, full_marks = rows, marks
    if 'minute_start_ms' in ds:
        first = ds['minute_start_ms']
        if type(first) is not int or first % MINUTE or not rows[0][0] <= first < start:
            raise ValueError('Minute history start must be an available minute before the test')
        skip = (first-rows[0][0])//MINUTE
        rows, marks = rows[skip:], marks[skip:]
    if rows[0][0] >= start or rows[-1][0]+MINUTE < end:
        raise ValueError('History does not cover replay period and warm-up')
    funding = {}
    for spec in ds['funding']:
        for raw in read_source(spec, directory, evidence, market=market):
            if raw['symbol'] != market['symbol']:
                raise ValueError('Funding symbol mismatch')
            t, rate = int(raw['fundingRateTimestamp']), float(raw['fundingRate'])
            if not math.isfinite(rate) or (t in funding and rate != funding[t]):
                raise ValueError('Invalid/conflicting funding rate')
            funding[t] = rate
    warm = {}
    for interval, spec in ds['warm'].items():
        source_minutes = spec['source_interval_minutes']
        bars = read_bars([spec], directory, evidence, 7, market=market)
        check_continuity(bars, source_minutes)
        warm[int(interval)] = aggregate(bars, int(interval), source_minutes)
    if cached is None:
        write_cache(path, key, full_rows, full_marks)
    return rows, marks, funding, item, warm, evidence
