"""Disk cache for public Bybit V5 funding history pages."""
import hashlib
import json
import math
from pathlib import Path
from tempfile import NamedTemporaryFile
from urllib.parse import urlencode

FUNDING_ENDPOINT = '/v5/market/funding/history'
FUNDING_LIMIT = 200


def funding_entries(page, request):
    try:
        result = page['result']
        rows = result['list']
        if (page['retCode'] != 0 or result['category'] != request['category']
                or not isinstance(rows, list) or len(rows) > request['limit']):
            raise ValueError('Invalid Bybit funding response')
        entries = {}
        for row in rows:
            raw_timestamp = row['fundingRateTimestamp']
            raw_rate = row['fundingRate']
            if type(raw_timestamp) not in (int, str) or type(raw_rate) not in (int, float, str):
                raise ValueError('Invalid Bybit funding timestamp or rate')
            timestamp = int(raw_timestamp)
            rate = float(raw_rate)
            if (row['symbol'] != request['symbol'] or not math.isfinite(rate)
                    or not request['startTime'] <= timestamp <= request['endTime']
                    or (timestamp in entries and entries[timestamp] != rate)):
                raise ValueError('Invalid or conflicting Bybit funding entry')
            entries[timestamp] = rate
        return entries
    except (KeyError, TypeError, OverflowError) as exc:
        raise ValueError('Malformed Bybit funding response') from exc


def read_funding_json(path):
    try:
        return json.loads(path.read_text(encoding='utf-8'))
    except (FileNotFoundError, ValueError):
        return None


def saved_funding_pages(directory, label, request, end):
    if label is None:
        return {}
    first = request['startTime']
    record = read_funding_json(directory / f'{label}.json')
    if record is None:
        # The per-window result may have been removed to rebuild the window.
        report = read_funding_json(directory / 'results.json')
        if isinstance(report, dict) and isinstance(report.get('records'), list):
            record = next((item for item in report['records']
                           if isinstance(item, dict) and item.get('label') == label
                           and item.get('start') == first and item.get('end') == end), None)
    if (not isinstance(record, dict) or record.get('label') != label
            or record.get('start') != first or record.get('end') != end):
        return {}

    archived = read_funding_json(directory / f'{label}-funding.json')
    if not isinstance(archived, list):
        return {}
    pages = {}
    cursor = end - 1
    count = 0
    try:
        for page in archived:
            if cursor < first:
                return {}
            entries = funding_entries(page, dict(request, endTime=cursor))
            pages[cursor] = page
            count += len(entries)
            cursor = min(entries, default=first) - 1
    except ValueError:
        return {}
    if cursor >= first or count != record.get('funding_records'):
        return {}
    return pages


def save_funding_page(path, page):
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = None
    try:
        with NamedTemporaryFile(mode='w', encoding='utf-8', dir=path.parent,
                                suffix='.tmp', delete=False) as handle:
            temporary = Path(handle.name)
            json.dump(page, handle, separators=(',', ':'))
        temporary.replace(path)
    finally:
        if temporary is not None:
            temporary.unlink(missing_ok=True)


def funding_history(directory, first, end, *, category, symbol, fetch, archive_label=None):
    """Return rates and raw pages for a fixed historical [first, end) window.

    fetch(endpoint, **params) retrieves uncached pages. archive_label can name
    a legacy annual result and its companion funding archive in directory.
    """
    base_request = dict(category=category, symbol=symbol, startTime=first, limit=FUNDING_LIMIT)
    funding = {}
    pages = []
    archived = None
    cursor = end - 1
    while cursor >= first:
        request = dict(base_request, endTime=cursor)
        key = hashlib.sha256(urlencode(sorted(request.items())).encode('ascii')).hexdigest()
        path = directory / 'funding-pages' / f'{key}.json'
        page = read_funding_json(path)
        try:
            entries = funding_entries(page, request)
        except ValueError:
            if archived is None:
                archived = saved_funding_pages(directory, archive_label, base_request, end)
            page = archived[cursor] if cursor in archived else fetch(FUNDING_ENDPOINT, **request)
            entries = funding_entries(page, request)
            save_funding_page(path, page)
        pages.append(page)
        funding.update(entries)
        cursor = min(entries, default=first) - 1
    return funding, pages
