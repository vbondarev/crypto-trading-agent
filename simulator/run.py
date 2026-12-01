"""Offline configurable replay. python -m simulator.run --config ... --out ...

SIGNAL orders can use strategy.add_groups for a shared confirmation filter
on all later orders. In per_group mode, set strategy.group_schedules.add
to one schedule per filter group. Other schedules use argument candle closes.
"""
import argparse
import csv
import hashlib
import json
from pathlib import Path
from .core import simulate, validate_config
from .data import load_data
from .signals import ClosedSeries, signal_events, validate_group_schedules
from .compare import compare_deals


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def strategy_schedule(strategy, engine_mode):
    mode = strategy['evaluation_schedule']
    if mode not in ('per_group', 'union_closes', 'legacy_trigger_only'):
        raise ValueError('Unknown evaluation schedule: '+str(mode))
    stages = ('entry', 'exit')
    if 'add_groups' in strategy:
        if engine_mode != 'SIGNAL':
            raise ValueError('add_groups requires SIGNAL order mode')
        groups = strategy['add_groups']
        if not isinstance(groups, list) or not groups or any(
            not isinstance(group, list) or not group for group in groups
        ):
            raise ValueError('add_groups requires non-empty filter groups')
        stages += ('add',)
    if mode == 'per_group':
        schedules = strategy.get('group_schedules')
        if not isinstance(schedules, dict) or set(schedules) != set(stages):
            raise ValueError('per_group requires group schedules for '+', '.join(stages))
        for stage in stages:
            validate_group_schedules(strategy[stage+'_groups'], schedules[stage])
        return schedules
    if 'group_schedules' in strategy:
        raise ValueError('Group schedules require per_group mode')
    return {}


def read_config(path):
    config = json.loads(path.read_text(encoding='utf-8'))
    if config['schema_version'] != 1:
        raise ValueError('Unsupported configuration version')
    validate_config(dict(config['engine'],allow_entry_on_exit_bar=config['execution']['allow_entry_on_exit_bar']))
    if not 0 <= config['engine']['reinvest'] <= 1:
        raise ValueError('Reinvestment must be a fraction between 0 and 1')
    strategy_schedule(config['strategy'], config['engine']['mode'])
    return config


class PreparedReplay:
    """Share candles and indicator series for one read-only market dataset."""

    def __init__(self, source, marks, funding, instrument):
        self.source = source
        self.execution_data = ([row[:5] for row in source.rows], marks, funding, instrument)


def replay(config, rows, marks, funding, instrument, warm, schedule=None, *, on_minute=None):
    prepared = PreparedReplay(ClosedSeries(rows, warm), marks, funding, instrument)
    return replay_prepared(config, prepared, schedule, on_minute=on_minute)


def replay_prepared(config, prepared, schedule=None, *, on_minute=None):
    start, end = config['period']['start_ms'], config['period']['end_ms']
    strategy, engine = config['strategy'], config['engine']
    execution = config['execution']
    schedules = strategy_schedule(strategy, engine['mode'])
    entry_mode = schedule or strategy['evaluation_schedule']
    source = prepared.source
    entry = signal_events(strategy['entry_groups'],source,start,end,
        entry_mode,legacy_tf=execution.get('legacy_trigger_tf'),
        group_schedules=schedules.get('entry') if entry_mode=='per_group' else None)
    action_schedule = 'per_group' if schedules else 'union_closes'
    exit_events = signal_events(strategy['exit_groups'],source,start,end,
        action_schedule,group_schedules=schedules.get('exit'))
    add_events = None
    if 'add_groups' in strategy:
        add_events = signal_events(strategy['add_groups'], source, start, end,
            action_schedule, group_schedules=schedules.get('add'))
    options = dict(engine,allow_entry_on_exit_bar=True if schedule=='legacy_trigger_only' else execution['allow_entry_on_exit_bar'])
    result, trades, curve = simulate(prepared.execution_data, entry,
        {engine['exit']:exit_events}, options, start, end,
        on_minute=on_minute, add_events=add_events)
    closed_net = sum(t['net']-t['funding'] for t in trades)
    positive = sum(max(0,t['net']-t['funding']) for t in trades)
    negative = -sum(min(0,t['net']-t['funding']) for t in trades)
    model, billed = config['service_fee_model'], {}
    for t in trades:
        month = t['exit_utc'][:7]
        fee = min(max(0,model['monthly_cap_usdt']-billed.get(month,0)),
                  model['positive_gross_share']*max(0,t['price_pnl']))
        billed[month] = billed.get(month,0)+fee
    result.update(platform_closed_net=closed_net, service_fee=sum(billed.values()),
        economic_net=result['total_net']-sum(billed.values()),
        profit_factor=positive/negative if negative else None,
        schedule=entry_mode)
    return result, trades, curve, entry


def write_rows(path, rows):
    if not rows:
        return
    with path.open('w',newline='',encoding='utf-8') as handle:
        writer = csv.DictWriter(handle,fieldnames=list(rows[0]))
        writer.writeheader(); writer.writerows(rows)


def run(config_path, out):
    config_path, out = config_path.resolve(), out.resolve()
    config = read_config(config_path)
    rows, marks, funding, instrument, warm, evidence = load_data(config,config_path.parent)
    print('INPUT VERIFIED:',config['market']['symbol'],len(rows),'minute bars',flush=True)
    out.mkdir(exist_ok=True,parents=True)
    results = []
    modes = [('configured',None)]
    if (config['strategy']['evaluation_schedule']=='union_closes'
            and 'reference' in config and 'legacy_trigger_tf' in config['execution']):
        modes = [('legacy-control','legacy_trigger_only'),('synchronized','union_closes')]
    prepared = PreparedReplay(ClosedSeries(rows, warm), marks, funding, instrument)
    for name, schedule in modes:
        result, trades, curve, signals = replay_prepared(config, prepared, schedule)
        write_rows(out/(name+'-trades.csv'),trades)
        write_rows(out/(name+'-equity.csv'),curve)
        (out/(name+'-signals.json')).write_text(json.dumps(sorted(signals)),encoding='utf-8')
        result['name'] = name
        results.append(result)
        print(name, 'Net',result['platform_closed_net'],'stops',result['stop_exits'],
              'closed',result['closed'],'open',result['open_count'],flush=True)
    comparison = None
    if 'reference' in config:
        reference_path = (config_path.parent/config['reference']['path']).resolve()
        if digest(reference_path) != config['reference']['sha256']:
            raise ValueError('Platform evidence hash mismatch')
        evidence[str(reference_path)] = config['reference']['sha256']
        reference = json.loads(reference_path.read_text(encoding='utf-8'))
        actual = reference['platform_results']
        corrected = results[-1]
        comparison = dict(reference_url=reference['url'],platform=actual,
            local=[{k:r[k] for k in ('name','platform_closed_net','mpu','equity_dd','closed','stop_exits','open_count','economic_net')} for r in results],
            net_delta=corrected['platform_closed_net']-actual['closed_net_usdt'],
            closed_delta=corrected['closed']-actual['closed_trades'],
            stop_delta=corrected['stop_exits']-actual['stop_exits'],
            platform_parity_proven=False)
    if 'comparison_deals' in config:
        if comparison is None:
            comparison = {}
        deal_spec = config['comparison_deals']
        deal_path = (config_path.parent/deal_spec['path']).resolve()
        if digest(deal_path) != deal_spec['sha256']:
            raise ValueError('Platform deal evidence hash mismatch')
        evidence[str(deal_path)] = digest(deal_path)
        comparison['deals'] = compare_deals(deal_path,trades)
    artifact = dict(status='DRAFT / NO_TRADE_READY',config=config,config_sha256=digest(config_path),
        source_sha256={p.name:digest(p) for p in Path(__file__).parent.glob('*.py')},
        inputs_sha256=evidence,results=results,comparison=comparison,
        limitations=['One-minute OHLC has no intrabar tick path, queue, partial fills or latency',
                     'No account portfolio or Cross liquidation model',
                     'Grid pull-up does not apply while holding a position; market first order has zero initial offset',
                     'Closed-state synchronization is implemented; exact Veles numerical and execution parity is a separate validation'])
    (out/'results.json').write_text(json.dumps(artifact,indent=2),encoding='utf-8')
    return artifact


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--config',type=Path,required=True)
    parser.add_argument('--out',type=Path,required=True)
    args = parser.parse_args()
    run(args.config,args.out)
