"""Compare normalized UI deal rows, without optimizing strategy parameters."""
import csv
from datetime import datetime, timezone, timedelta
from decimal import Decimal, ROUND_DOWN


CENT = Decimal('0.01')


def _drawdown(amounts):
    balance = peak = maximum = Decimal(0)
    for amount in amounts:
        balance += amount
        peak = max(peak, balance)
        maximum = max(maximum, peak - balance)
    return float(maximum)


def closed_balance_metrics(trades):
    """Compare the realized platform Net curve at full and UI precision."""
    ordered = sorted(trades, key=lambda trade: (datetime.fromisoformat(trade['exit_utc']),
                                                datetime.fromisoformat(trade['entry_utc'])))
    amounts = [Decimal(str(t['net'] - t['funding'])) for t in ordered]
    # Suppress binary arithmetic noise at exact cent boundaries for UI formatting.
    displayed = [round(amount, 12).quantize(CENT, rounding=ROUND_DOWN) for amount in amounts]
    return dict(closed_balance_drawdown_usdt=_drawdown(amounts),
                closed_balance_drawdown_ui_usdt=_drawdown(displayed),
                closed_net_ui_usdt=float(sum(displayed)))


def _first_difference(actual, local, local_open):
    candidates = []
    for entry in actual.keys() | local.keys():
        platform_deal = actual.get(entry)
        local_deal = local.get(entry)
        # The Veles CSV lists closed deals. A currently open local deal alone
        # does not establish that an entry is missing on the platform.
        if local_open is not None and entry == local_open['entry']:
            local_deal = local_open
        if platform_deal is None or local_deal is None:
            candidates.append((entry, 'entry', entry, ['entry'], platform_deal, local_deal))
            continue
        compared = ('exit',) if local_deal['exit'] is None else ('exit', 'reason', 'filled')
        fields = [key for key in compared
                  if platform_deal[key] != local_deal[key]]
        if fields:
            known_exits = [deal['exit'] for deal in (platform_deal, local_deal)
                           if deal['exit'] is not None]
            # Grid totals are only observable at exit in the comparison CSV.
            kind = 'grid_count' if fields == ['filled'] else 'exit'
            candidates.append((min(known_exits), kind, entry, fields, platform_deal, local_deal))
    if not candidates:
        return None

    at, kind, entry, fields, veles, replay = min(
        candidates, key=lambda x: (x[0], x[1] == 'entry', x[2]),
    )

    def describe(deal):
        if deal is None:
            return None
        raw_exit = deal.get('raw_exit', deal['exit'])
        result = dict(entry_utc=deal['entry'].astimezone(timezone.utc).isoformat(),
                      exit_utc=raw_exit.astimezone(timezone.utc).isoformat() if raw_exit else None,
                      exit_reason=deal['reason'], filled=deal['filled'])
        if raw_exit != deal['exit']:
            result['normalized_exit_utc'] = deal['exit'].astimezone(timezone.utc).isoformat()
        return result

    return dict(kind=kind, at_utc=at.astimezone(timezone.utc).isoformat(),
                entry_utc=entry.astimezone(timezone.utc).isoformat(), fields=fields,
                veles=describe(veles), local=describe(replay))


def compare_deals(platform_path, local_trades, *, local_open=None, veles_calculation=None, exit_kind=None):
    with platform_path.open(encoding='utf-8') as handle:
        platform = list(csv.DictReader(handle))
    zone = timezone(timedelta(hours=3))
    def parse(text):
        return datetime.strptime(text,'%d.%m.%Y %H:%M').replace(tzinfo=zone)
    actual = {parse(t['entry_msk']):t for t in platform}
    local = {datetime.fromisoformat(t['entry_utc']):t for t in local_trades}
    normalize_fixed_take = veles_calculation == 'Full Candle' and exit_kind == 'fixed'
    observed_deals = {}
    for entry, trade in actual.items():
        raw_exit = parse(trade['exit_msk'])
        reason = trade['reason']
        # The minute label for this Veles take identifies the bar, while replay uses its closing boundary.
        exit_time = raw_exit + timedelta(minutes=1) if normalize_fixed_take and reason == 'TP' else raw_exit
        observed_deals[entry] = dict(entry=entry, raw_exit=raw_exit, exit=exit_time, reason=reason,
                                     filled=int(trade['grid'].split('/')[0]))
    simulated_deals = {
        entry: dict(entry=entry, exit=datetime.fromisoformat(t['exit_utc']),
                    reason=t['exit_reason'], filled=t['filled'])
        for entry, t in local.items()
    }
    open_deal = None
    if local_open is not None:
        open_deal = dict(entry=datetime.fromisoformat(local_open['entry_utc']),
                         exit=None, reason=None, filled=local_open['filled'])
    shared = sorted(actual.keys() & local.keys())
    rows = []
    for start in shared:
        a, b = observed_deals[start], simulated_deals[start]
        expected_end, observed_end = a['exit'], b['exit']
        raw_platform_end = a['raw_exit']
        rows.append(dict(entry_utc=start.isoformat(),platform_exit=raw_platform_end.isoformat(),
            platform_exit_normalized=expected_end.isoformat(),
            platform_exit_adjustment_seconds=(expected_end-raw_platform_end).total_seconds(),
            local_exit=observed_end.isoformat(),exit_seconds_delta=(observed_end-expected_end).total_seconds(),
            platform_reason=a['reason'],local_reason=b['reason'],
            platform_grid=a['filled'],local_grid=b['filled'],
            platform_net_rounded=float(actual[start]['net_usdt']),
            local_net=local[start]['net']-local[start]['funding']))
    platform_ordered = sorted(platform, key=lambda trade: (parse(trade['exit_msk']),
                                                            parse(trade['entry_msk'])))
    platform_amounts = (Decimal(trade['net_usdt']) for trade in platform_ordered)
    platform_drawdown = _drawdown(platform_amounts)
    local_metrics = closed_balance_metrics(local_trades)
    return dict(platform_rows=len(actual),local_rows=len(local),matching_entries=len(shared),
        matching_exit_times=sum(t['exit_seconds_delta']==0 for t in rows),
        matching_exit_reasons=sum(t['platform_reason']==t['local_reason'] for t in rows),
        matching_grid_fills=sum(t['platform_grid']==t['local_grid'] for t in rows),
        only_platform_entries=[t.isoformat() for t in sorted(actual.keys()-local.keys())],
        only_local_entries=[t.isoformat() for t in sorted(local.keys()-actual.keys())],
        displayed_platform_net_sum=sum(float(t['net_usdt']) for t in platform),
        platform_closed_balance_drawdown_ui_usdt=platform_drawdown,
        local_closed_balance=local_metrics,
        closed_balance_drawdown_ui_delta_usdt=(
            round(local_metrics['closed_balance_drawdown_ui_usdt'] - platform_drawdown, 2)),
        note=('Counts use closed deals. Unmatched entries refer to the supplied CSV. '
              'UI net values have cent precision and timestamps have minute precision. '
              'Exit deltas use the normalized platform timestamp. '
              'Drawdowns cover supplied deals ordered by close and then open. '
              'Local UI values are truncated toward zero. '
              'Grid totals do not identify individual fill times.'),
        first_difference=_first_difference(observed_deals, simulated_deals, open_deal),
        rows=rows)
