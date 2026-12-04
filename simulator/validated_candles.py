"""Binary cache of validated Trade and Mark candle rows."""
import hashlib
import json
import struct
from pathlib import Path
from tempfile import NamedTemporaryFile

# Bump the version when the binary format or source validation changes.
_MAGIC = b'SIMBARS2'
_HEADER = struct.Struct('<8s32sQ')
_TRADE = struct.Struct('<q6d')
_MARK = struct.Struct('<q4d')
_CHECKSUM_SIZE = hashlib.sha256().digest_size


def cache_location(directory, trade_specs, mark_specs, market):
    hashes = [[spec['sha256'] for spec in specs] for specs in (trade_specs, mark_specs)]
    key = hashlib.sha256(_MAGIC + json.dumps([market, hashes], sort_keys=True, separators=(',', ':')).encode('ascii')).digest()
    return directory / '.simulator-cache' / f'{key.hex()}.bin', key


def read_cache(path, key):
    try:
        payload = memoryview(path.read_bytes())
    except OSError:
        return None
    if len(payload) < _HEADER.size + _CHECKSUM_SIZE:
        return None
    magic, actual_key, count = _HEADER.unpack_from(payload)
    if magic != _MAGIC or actual_key != key or not count:
        return None
    trade_end = _HEADER.size + count * _TRADE.size
    mark_end = trade_end + count * _MARK.size
    if mark_end + _CHECKSUM_SIZE != len(payload):
        return None
    if hashlib.sha256(payload[:mark_end]).digest() != payload[mark_end:]:
        return None
    trade = [list(row) for row in _TRADE.iter_unpack(payload[_HEADER.size:trade_end])]
    mark = [list(row) for row in _MARK.iter_unpack(payload[trade_end:mark_end])]
    return trade, mark


def write_cache(path, key, trade, mark):
    count = len(trade)
    size = _HEADER.size + count * (_TRADE.size + _MARK.size)
    payload = bytearray(size + _CHECKSUM_SIZE)
    _HEADER.pack_into(payload, 0, _MAGIC, key, count)
    offset = _HEADER.size
    temporary = None
    try:
        for record, rows in ((_TRADE, trade), (_MARK, mark)):
            for row in rows:
                record.pack_into(payload, offset, *row)
                offset += record.size
        payload[size:] = hashlib.sha256(memoryview(payload)[:size]).digest()
        path.parent.mkdir(parents=True, exist_ok=True)
        with NamedTemporaryFile(dir=path.parent, suffix='.tmp', delete=False) as handle:
            temporary = Path(handle.name)
            handle.write(payload)
        temporary.replace(path)
    except (OSError, struct.error, OverflowError):
        # The original inputs have already been validated and can still be replayed.
        pass
    finally:
        if temporary is not None:
            try:
                temporary.unlink(missing_ok=True)
            except OSError:
                pass
