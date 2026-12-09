"""Compare normalized UI deal rows, without optimizing strategy parameters."""
import csv
from datetime import datetime, timezone, timedelta
from decimal import Decimal, ROUND_DOWN, ROUND_HALF_UP


CENT = Decimal('0.01')
CENT_ROUNDING = {'half_up': ROUND_HALF_UP, 'truncate': ROUND_DOWN}


def _drawdown(amounts):
    balance = peak = maximum = Decimal(0)
    for amount in amounts:
        balance += amount
        peak = max(peak, balance)
        maximum = max(maximum, peak - balance)
    return float(maximum)


def _round_closed_net(amount, rounding):
    # Suppress binary arithmetic noise at exact cent boundaries for UI formatting.
    return round(amount, 12).quantize(CENT, rounding=rounding)


def closed_balance_metrics(trades, *, rounding='truncate'):
    """Compare the realized platform Net curve at full and UI precision."""
    ordered = sorted(trades, key=lambda trade: (datetime.fromisoformat(trade['exit_utc']),
                                                datetime.fromisoformat(trade['entry_utc'])))
    amounts = [Decimal(str(t['net'] - t['funding'])) for t in ordered]
    cent_rounding = CENT_ROUNDING[rounding]
    displayed = [_round_closed_net(amount, cent_rounding) for amount in amounts]
    return dict(closed_balance_drawdown_usdt=_drawdown(amounts),
                closed_balance_drawdown_ui_usdt=_drawdown(displayed),
                closed_net_ui_usdt=float(sum(displayed)))


def select_closed_balance_rounding(requested, net_pairs=()):
    """Select a mode only when it agrees with every comparable journal amount."""
    matches = {mode: sum(_round_closed_net(local, rounding) == veles for local, veles in net_pairs)
               for mode, rounding in CENT_ROUNDING.items()}
    count = len(net_pairs)
    selected = 'truncate'
    if not count:
        status = 'no_comparable_net'
    else:
        consistent = [mode for mode, matched in matches.items() if matched == count]
        if len(consistent) == 1:
            selected, status = consistent[0], 'confirmed'
        else:
            status = 'equivalent' if consistent else 'unconfirmed'
    journal_selection = dict(requested='auto', selected=selected, status=status,
                             compared_closed_deals=count, matches=matches)
    return resolve_rounding(requested, journal_selection, fallback='truncate')


def resolve_rounding(requested, journal_selection, *, fallback):
    """Apply an explicit setting or the mode inferred from comparable deal Net."""
    if requested != 'auto':
        return dict(journal_selection, requested=requested, selected=requested, status='manual')
    if journal_selection['status'] == 'confirmed':
        return journal_selection
    return dict(journal_selection, selected=fallback)


def _local_exit_reason_for_comparison(platform_reason, local_reason):
    if platform_reason == 'STOP' and local_reason in ('SIGNAL_STOP', 'BREAK_EVEN'):
        return 'STOP'
    return local_reason


def _first_difference(actual, local, local_open, *, missing_platform_fills=False):
    candidates = []
    for entry in actual.keys() | local.keys():
        platform_deal = actual.get(entry)
        local_deal = local.get(entry)
        # The Veles CSV lists closed deals. A currently open local deal alone
        # does not establish that an entry is missing on the platform.
        if local_open is not None and entry == local_open['entry']:
            local_deal = local_open
        if platform_deal is None and missing_platform_fills:
            continue
        if platform_deal is None or local_deal is None:
            candidates.append((entry, 'entry', entry, ['entry'], platform_deal, local_deal))
            continue
        compared = ('exit',) if local_deal['exit'] is None else ('exit', 'reason', 'filled')
        normalized_reason = _local_exit_reason_for_comparison(platform_deal['reason'], local_deal['reason'])
        fields = [key for key in compared
                  if platform_deal[key] != (normalized_reason if key == 'reason' else local_deal[key])]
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
        raw_entry = deal.get('raw_entry', deal['entry'])
        raw_exit = deal.get('raw_exit', deal['exit'])
        result = dict(entry_utc=raw_entry.astimezone(timezone.utc).isoformat(),
                      exit_utc=raw_exit.astimezone(timezone.utc).isoformat() if raw_exit else None,
                      exit_reason=deal['reason'], filled=deal['filled'])
        if deal.get('entry_fill') is not None:
            result['entry_fill_utc'] = deal['entry_fill'].astimezone(timezone.utc).isoformat()
            result['normalized_entry_utc'] = deal['entry'].astimezone(timezone.utc).isoformat()
        if raw_exit != deal['exit']:
            result['normalized_exit_utc'] = deal['exit'].astimezone(timezone.utc).isoformat()
        return result

    local_details = describe(replay)
    if veles is not None and replay is not None:
        normalized_reason = _local_exit_reason_for_comparison(veles['reason'], replay['reason'])
        if normalized_reason != replay['reason']:
            local_details['normalized_exit_reason'] = normalized_reason
    return dict(kind=kind, at_utc=at.astimezone(timezone.utc).isoformat(),
                entry_utc=entry.astimezone(timezone.utc).isoformat(), fields=fields,
                veles=describe(veles), local=local_details)


def _displayed_net(text):
    value = text.strip()
    return None if value in ('', '-', '–', '—') else Decimal(value)


def _platform_entry_times(deal):
    fill = deal['entry_fill']
    return dict(platform_entry=deal['raw_entry'].isoformat(),
                platform_entry_fill=fill.isoformat() if fill is not None else None,
                platform_entry_normalized=deal['entry'].isoformat())


def compare_deals(platform_path, local_trades, *, local_open=None, veles_calculation=None, exit_kind=None,
                  limit_entry=False, closed_balance_rounding='auto'):
    with platform_path.open(encoding='utf-8') as handle:
        platform = list(csv.DictReader(handle))
    zone = timezone(timedelta(hours=3))
    def parse(text):
        return datetime.strptime(text,'%d.%m.%Y %H:%M').replace(tzinfo=zone)
    local = {datetime.fromisoformat(t['entry_utc']):t for t in local_trades}
    normalize_take_exit = veles_calculation == 'Full Candle' and exit_kind in ('fixed', 'partial')
    normalize_limit_entry = veles_calculation == 'Full Candle' and limit_entry
    minute = timedelta(minutes=1)
    observed_deals = {}
    missing_platform_fills = []
    for trade in platform:
        raw_entry = parse(trade['entry_msk'])
        fill_text = (trade.get('entry_fill_msk') or '').strip()
        entry_fill = parse(fill_text) if fill_text else None
        if limit_entry and entry_fill is None:
            missing_platform_fills.append(raw_entry)
            continue
        entry = entry_fill or raw_entry
        if normalize_limit_entry:
            entry += minute
        if entry in observed_deals:
            raise ValueError(f'Duplicate Veles entry timestamp: {entry.isoformat()}')
        raw_exit = parse(trade['exit_msk'])
        reason = trade['reason']
        # The deal's TP reason identifies the take that closed the position.
        exit_time = raw_exit + minute if normalize_take_exit and reason == 'TP' else raw_exit
        observed_deals[entry] = dict(entry=entry, raw_entry=raw_entry, entry_fill=entry_fill,
                                     raw_exit=raw_exit, exit=exit_time, reason=reason,
                                     filled=int(trade['grid'].split('/')[0]), net=_displayed_net(trade['net_usdt']))
    simulated_deals = {
        entry: dict(entry=entry, exit=datetime.fromisoformat(t['exit_utc']),
                    reason=t['exit_reason'], filled=t['filled'])
        for entry, t in local.items()
    }
    open_deal = None
    if local_open is not None:
        open_deal = dict(entry=datetime.fromisoformat(local_open['entry_utc']),
                         exit=None, reason=None, filled=local_open['filled'])
    shared = sorted(observed_deals.keys() & local.keys())
    rows = []
    net_pairs = []
    for start in shared:
        a, b = observed_deals[start], simulated_deals[start]
        expected_end, observed_end = a['exit'], b['exit']
        raw_platform_end = a['raw_exit']
        local_net = local[start]['net'] - local[start]['funding']
        if expected_end == observed_end and a['filled'] == b['filled'] and a['net'] is not None:
            net_pairs.append((Decimal(str(local_net)), a['net']))
        rows.append(dict(entry_utc=start.isoformat(), **_platform_entry_times(a),
            local_entry=b['entry'].isoformat(), platform_exit=raw_platform_end.isoformat(),
            platform_exit_normalized=expected_end.isoformat(),
            platform_exit_adjustment_seconds=(expected_end-raw_platform_end).total_seconds(),
            local_exit=observed_end.isoformat(),exit_seconds_delta=(observed_end-expected_end).total_seconds(),
            platform_reason=a['reason'],local_reason=b['reason'],
            local_reason_normalized=_local_exit_reason_for_comparison(a['reason'], b['reason']),
            platform_grid=a['filled'],local_grid=b['filled'],
            platform_net_rounded=float(a['net']) if a['net'] is not None else None,
            local_net=local_net))
    platform_ordered = sorted(platform, key=lambda trade: (parse(trade['exit_msk']),
                                                            parse(trade['entry_msk'])))
    platform_amounts = [_displayed_net(trade['net_usdt']) for trade in platform_ordered]
    has_all_net = all(amount is not None for amount in platform_amounts)
    platform_drawdown = _drawdown(platform_amounts) if has_all_net else None
    journal_selection = select_closed_balance_rounding('auto', net_pairs)
    rounding_selection = resolve_rounding(closed_balance_rounding, journal_selection, fallback='truncate')
    selected_rounding = rounding_selection['selected']
    local_metrics = closed_balance_metrics(local_trades, rounding=selected_rounding)
    only_platform = sorted(observed_deals.keys() - local.keys())
    unmatched_local = [t.isoformat() for t in sorted(local.keys() - observed_deals.keys())]
    return dict(platform_rows=len(platform),local_rows=len(local),matching_entries=len(shared),
        matching_exit_times=sum(t['exit_seconds_delta']==0 for t in rows),
        matching_exit_reasons=sum(t['platform_reason']==t['local_reason_normalized'] for t in rows),
        matching_raw_exit_reasons=sum(t['platform_reason']==t['local_reason'] for t in rows),
        matching_grid_fills=sum(t['platform_grid']==t['local_grid'] for t in rows),
        only_platform_entries=[t.isoformat() for t in only_platform],
        only_platform_entry_times=[_platform_entry_times(observed_deals[t]) for t in only_platform],
        only_local_entries=[] if missing_platform_fills else unmatched_local,
        local_entries_unverified=unmatched_local if missing_platform_fills else [],
        platform_entries_without_fill=[t.isoformat() for t in sorted(missing_platform_fills)],
        displayed_platform_net_sum=float(sum(platform_amounts)) if has_all_net else None,
        platform_closed_balance_drawdown_ui_usdt=platform_drawdown,
        journal_net_rounding_selection=journal_selection,
        closed_balance_rounding_selection=rounding_selection,
        local_closed_balance=local_metrics,
        closed_balance_drawdown_ui_delta_usdt=(
            None if platform_drawdown is None else round(local_metrics['closed_balance_drawdown_ui_usdt'] - platform_drawdown, 2)),
        note=('Counts use closed deals. Unmatched entries refer to the supplied CSV. '
              'Limit entries use the first order fill. Full Candle fill minutes are compared at their closing boundary. '
              'UI net values have cent precision. Entry and exit matching use normalized platform timestamps. '
              'Veles STOP also matches local SIGNAL_STOP and BREAK_EVEN. '
              'Drawdowns cover supplied deals ordered by close and then open. '
              f'Local UI values use {selected_rounding} rounding per deal. '
              'Grid totals do not identify individual fill times.'),
        first_difference=_first_difference(observed_deals, simulated_deals, open_deal,
                                           missing_platform_fills=bool(missing_platform_fills)),
        rows=rows)
