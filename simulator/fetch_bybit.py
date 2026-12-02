"""Fetch a hash-pinned Bybit linear perpetual dataset for the offline replay."""

import argparse
import hashlib
import json
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
from http.client import HTTPSConnection, HTTPException
from pathlib import Path
from threading import local
from time import monotonic, sleep
from urllib.parse import urlencode

from .indicators import MINUTE


HOST = 'api.bybit.com'
CANDLE_LIMIT = 1000
_worker = local()


def fetch(endpoint, **params):
    route = f'/v5/market/{endpoint}?{urlencode(params)}'
    for attempt in range(5):
        try:
            if not hasattr(_worker, 'connection'):
                _worker.connection = HTTPSConnection(HOST, timeout=20)
            sleep(max(0, getattr(_worker, 'next_request', 0) - monotonic()))
            _worker.next_request = monotonic() + .10
            _worker.connection.request('GET', route, headers={'Accept': 'application/json'})
            response = _worker.connection.getresponse()
            payload = response.read()
            if response.status in (429, 500, 502, 503, 504):
                raise OSError(f'HTTP {response.status}')
            if response.status != 200:
                raise ValueError(f'HTTP {response.status} from {route}')
            page = json.loads(payload)
            if page.get('retCode') == 10006:
                raise OSError('Bybit rate limit')
            if page.get('retCode') != 0:
                raise ValueError(f'{route}: {page.get("retMsg")}')
            return payload, page
        except (OSError, HTTPException):
            if hasattr(_worker, 'connection'):
                _worker.connection.close()
                del _worker.connection
            if attempt == 4:
                raise
            sleep(2 ** attempt)


def store(directory, name, payload):
    path = directory / name
    temp = path.with_suffix('.tmp')
    temp.write_bytes(payload)
    temp.replace(path)
    return {'path': name, 'sha256': hashlib.sha256(payload).hexdigest()}


def collect(symbol, start, end, directory):
    if start >= end or start % MINUTE or end % MINUTE:
        raise ValueError('Start and end must be ordered minute boundaries')
    directory.mkdir(parents=True, exist_ok=True)
    market = {'category': 'linear', 'symbol': symbol}
    identity = {'symbol': symbol, 'contractType': 'LinearPerpetual', 'settleCoin': 'USDT'}
    payload, page = fetch('instruments-info', **market)
    items = page['result']['list']
    if len(items) != 1 or any(items[0].get(key) != value for key, value in identity.items()):
        raise ValueError('Unexpected Bybit instrument')
    instrument = store(directory, 'instrument.json', payload)
    # Include one pre-period minute for the replay loader.
    starts = range(start - MINUTE, end, CANDLE_LIMIT * MINUTE)
    endpoints = {'trade': 'kline', 'mark': 'mark-price-kline'}

    def candle_page(job):
        kind, lo = job
        hi = min(lo + CANDLE_LIMIT * MINUTE, end)
        payload, page = fetch(endpoints[kind], **market, interval=1, start=lo, end=hi - 1,
                              limit=CANDLE_LIMIT)
        result = page['result']
        if result.get('symbol') != symbol or result.get('category') != 'linear':
            raise ValueError(f'Unexpected {kind} market at {lo}')
        times = sorted(int(row[0]) for row in result['list'])
        if times != list(range(lo, hi, MINUTE)):
            raise ValueError(f'Incomplete {kind} page {lo}–{hi}: {len(times)} candles')
        return kind, store(directory, f'{kind}-{lo}.json', payload)

    data = dict(instrument=instrument, source_interval_minutes=1, trade=[], mark=[], funding=[], warm={})
    jobs = [(kind, lo) for lo in starts for kind in endpoints]
    with ThreadPoolExecutor(max_workers=8) as pool:
        for count, (kind, spec) in enumerate(pool.map(candle_page, jobs), 1):
            data[kind].append(spec)
            if count % 100 == 0 or count == len(jobs):
                print(f'Validated candle pages: {count}/{len(jobs)}', flush=True)

    cursor = end - 1
    while cursor >= start:
        payload, page = fetch('funding/history', **market, endTime=cursor,
                              startTime=start, limit=200)
        rows = page['result']['list']
        if not rows:
            break
        times = [int(row['fundingRateTimestamp']) for row in rows]
        if any(row['symbol'] != symbol for row in rows) or not all(start <= t <= cursor for t in times):
            raise ValueError('Unexpected Bybit funding page')
        data['funding'].append(store(directory, f'funding-{cursor}.json', payload))
        cursor = min(times) - 1
    if not data['funding']:
        raise ValueError('No funding observations for the period')
    manifest = dict(market=identity, period=dict(start_ms=start, end_ms=end), data=data,
                    source=f'https://{HOST}/v5/market/', retrieved_utc=datetime.now(timezone.utc).isoformat())
    store(directory, 'manifest.json', json.dumps(manifest, indent=2).encode('utf-8'))


def utc_ms(value):
    parsed = datetime.fromisoformat(value)
    if parsed.utcoffset() is None:
        raise ValueError('An explicit UTC offset is required')
    return int(parsed.timestamp() * 1000)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--symbol', required=True)
    parser.add_argument('--start', required=True, type=utc_ms)
    parser.add_argument('--end', required=True, type=utc_ms)
    parser.add_argument('--out', required=True, type=Path)
    args = parser.parse_args()
    collect(args.symbol, args.start, args.end, args.out)
