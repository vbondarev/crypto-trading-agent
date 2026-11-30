"""Compare normalized UI deal rows, without optimizing strategy parameters."""
import csv
from datetime import datetime, timezone, timedelta


def compare_deals(platform_path, local_trades):
    with platform_path.open(encoding='utf-8') as handle:
        platform = list(csv.DictReader(handle))
    zone = timezone(timedelta(hours=3))
    def parse(text):
        return datetime.strptime(text,'%d.%m.%Y %H:%M').replace(tzinfo=zone)
    actual = {parse(t['entry_msk']):t for t in platform}
    local = {datetime.fromisoformat(t['entry_utc']):t for t in local_trades}
    shared = sorted(actual.keys() & local.keys())
    rows = []
    for start in shared:
        a,b = actual[start],local[start]
        expected_end, observed_end = parse(a['exit_msk']),datetime.fromisoformat(b['exit_utc'])
        rows.append(dict(entry_utc=start.isoformat(),platform_exit=expected_end.isoformat(),
            local_exit=observed_end.isoformat(),exit_seconds_delta=(observed_end-expected_end).total_seconds(),
            platform_reason=a['reason'],local_reason=b['exit_reason'],
            platform_grid=int(a['grid'].split('/')[0]),local_grid=b['filled'],
            platform_net_rounded=float(a['net_usdt']),local_net=b['net']-b['funding']))
    return dict(platform_rows=len(actual),local_rows=len(local),matching_entries=len(shared),
        matching_exit_times=sum(t['exit_seconds_delta']==0 for t in rows),
        matching_exit_reasons=sum(t['platform_reason']==t['local_reason'] for t in rows),
        matching_grid_fills=sum(t['platform_grid']==t['local_grid'] for t in rows),
        only_platform_entries=[t.isoformat() for t in sorted(actual.keys()-local.keys())],
        only_local_entries=[t.isoformat() for t in sorted(local.keys()-actual.keys())],
        displayed_platform_net_sum=sum(float(t['net_usdt']) for t in platform),
        note='UI net values rounded to 0.01 USDT; time values displayed to minute; this is not a tick-precision export',
        rows=rows)
