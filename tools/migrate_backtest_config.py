"""One-time conversion of a local Python backtest configuration to a .NET file."""

import argparse
import json
import os
import sys
import tempfile
from pathlib import Path

from simulator.core import validate_config
from simulator.indicators import validate_window
from simulator.research_indicators import INDICATORS
from simulator.run import strategy_schedule


FORMAT = 'simulator-dotnet-backtest'
OPERATORS = {'lt': 'LessThan', 'gt': 'GreaterThan', 'cross_up': 'CrossUp', 'cross_down': 'CrossDown'}
MODES = {'union_closes': 'UnionCloses', 'per_group': 'PerGroup', 'legacy_trigger_only': 'LegacyTriggerOnly'}
CLOCKS = {'argument_closes': 'ArgumentCloses', 'fixed_closes': 'FixedCloses'}
FIELDS = {field.upper(): field for field in ('Open', 'High', 'Low', 'Close', 'Volume', 'Turnover')}
INDICATOR_FIELDS = {
    'Exponential Moving Average': ('ExponentialMovingAverage', ('period',)),
    'Relative Strength Index': ('RelativeStrengthIndex', ('period',)),
    'Money Flow Index': ('MoneyFlowIndex', ('period',)),
    'MACD (Trend)': ('MacdTrend', ('fast', 'slow', 'period')),
    'Parabolic SAR': ('ParabolicSar', ('start', 'increment', 'maximum')),
}


def members(value, path, required, optional=()):
    if not isinstance(value, dict):
        raise ValueError(f'{path}: expected an object')
    unknown = value.keys() - set(required) - set(optional)
    if unknown:
        raise ValueError(f'{path}.{min(unknown)}: unsupported field')
    missing = set(required) - value.keys()
    if missing:
        raise ValueError(f'{path}.{min(missing)}: required field')
    return value


def choice(value, options, path):
    if not isinstance(value, (str, int)) or type(value) is bool or value not in options:
        raise ValueError(f'{path}: unsupported value {value!r}')
    return options[value]


def positive_integer(value, path):
    if type(value) is not int or not 1 <= value <= 2_147_483_647:
        raise ValueError(f'{path}: expected a positive 32-bit integer')
    return value


def finite_number(value, path):
    if type(value) not in (int, float) or not -sys.float_info.max <= value <= sys.float_info.max:
        raise ValueError(f'{path}: expected a finite number')
    return value


def flag(value, path):
    if type(value) is not bool:
        raise ValueError(f'{path}: expected a boolean')
    return value


def convert_argument(argument, path):
    if not isinstance(argument, dict) or 'name' not in argument:
        raise ValueError(f'{path}.name: required field')
    name = argument['name']
    if not isinstance(name, str):
        raise ValueError(f'{path}.name: expected an indicator name')
    if name == 'Constant':
        members(argument, path, ('name', 'value'))
        return {'spec': {'kind': 'Constant', 'constant': finite_number(argument['value'], f'{path}.value')}}

    common = ('name', 'tf', 'method')
    interval = positive_integer(argument.get('tf'), f'{path}.tf')
    if argument.get('method') != 'closed':
        raise ValueError(f'{path}.method: only closed candles are supported')
    shift = argument.get('shift', 0)
    if type(shift) is not int or not 0 <= shift <= 2_147_483_647:
        raise ValueError(f'{path}.shift: expected a nonnegative 32-bit integer')

    spec = {'interval_minutes': interval}
    if name == 'Candle':
        members(argument, path, (*common, 'source'), ('shift',))
        spec.update(kind='Candle', field=choice(argument['source'], FIELDS, f'{path}.source'))
    elif name in INDICATOR_FIELDS:
        kind, keys = INDICATOR_FIELDS[name]
        members(argument, path, (*common, *keys), ('shift',))
        spec['kind'] = kind
        for key in keys:
            validate = positive_integer if key in ('period', 'fast', 'slow') else finite_number
            spec[key] = validate(argument[key], f'{path}.{key}')
    elif name in INDICATORS:
        defaults = INDICATORS[name][1]
        members(argument, path, common, ('shift', *defaults))
        parameters = {}
        for key in defaults:
            if key not in argument:
                continue
            value = argument[key]
            if key == 'atr_period' and value is None:
                parameters[key] = None
                continue
            parameter_path = f'{path}.{key}'
            if key in ('k', 'sigma', 'inner_amp'):
                if finite_number(value, parameter_path) <= 0:
                    raise ValueError(f'{parameter_path}: expected a positive number')
            elif key == 'offset' and name == 'Arnaud Legoux Moving Average':
                if not 0 <= finite_number(value, parameter_path) <= 1:
                    raise ValueError(f'{parameter_path}: expected a fraction from 0 to 1')
            elif key != 'offset' or type(value) is not int or value != 0:
                number = positive_integer(value, parameter_path)
                if name == 'Least Squares Moving Average' and key == 'period' and number < 2:
                    raise ValueError(f'{parameter_path}: expected a period of at least two')
            parameters[key] = value
        spec.update(kind='Research', research_model={'name': name, 'parameters': parameters})
    else:
        raise ValueError(f'{path}.name: unsupported indicator {name!r}')
    return {'spec': spec, 'shift': shift}


def convert_groups(groups, path):
    if not isinstance(groups, list) or not groups:
        raise ValueError(f'{path}: expected nonempty filter groups')
    converted = []
    for group_index, group in enumerate(groups):
        if not isinstance(group, list) or not group:
            raise ValueError(f'{path}[{group_index}]: expected nonempty conditions')
        conditions = []
        for index, condition in enumerate(group):
            condition_path = f'{path}[{group_index}][{index}]'
            members(condition, condition_path, ('operator', 'left', 'right'))
            conditions.append({
                'operator': choice(condition['operator'], OPERATORS, f'{condition_path}.operator'),
                'left': convert_argument(condition['left'], f'{condition_path}.left'),
                'right': convert_argument(condition['right'], f'{condition_path}.right'),
            })
        converted.append(conditions)
    return converted


def convert_strategy(strategy, execution, engine):
    members(strategy, 'strategy', ('evaluation_schedule', 'entry_groups'),
            ('exit_groups', 'add_groups', 'stop_groups', 'group_schedules'))
    mode = choice(strategy['evaluation_schedule'], MODES, 'strategy.evaluation_schedule')
    try:
        schedules = strategy_schedule(strategy, engine['mode'], exit_kind=engine['exit'],
                                      signal_stop=engine.get('signal_stop') is not None)
    except (KeyError, TypeError, ValueError) as error:
        raise ValueError(f'strategy.group_schedules: {error}') from error

    converted = {'mode': mode}
    if mode == 'LegacyTriggerOnly':
        converted['legacy_trigger_minutes'] = positive_integer(execution.get('legacy_trigger_tf'),
                                                               'execution.legacy_trigger_tf')
    stages = ['entry']
    if engine['exit'] != 'partial':
        stages.append('exit')
    stages.extend(stage for stage in ('add', 'stop') if f'{stage}_groups' in strategy)
    for stage in stages:
        key = f'{stage}_groups'
        rules = {'groups': convert_groups(strategy.get(key), f'strategy.{key}')}
        if mode == 'PerGroup':
            clocks = []
            for index, clock in enumerate(schedules[stage]):
                converted_clock = {'mode': CLOCKS[clock['mode']]}
                if 'intervals' in clock:
                    clock_path = f'strategy.group_schedules.{stage}[{index}].intervals'
                    converted_clock['intervals'] = [
                        positive_integer(interval, f'{clock_path}[{i}]') for i, interval in enumerate(clock['intervals'])
                    ]
                clocks.append(converted_clock)
            rules['clocks'] = clocks
        converted[stage] = rules
    return converted


def convert_options(engine, execution):
    members(execution, 'execution', ('veles_calculation', 'allow_entry_on_exit_bar'), ('legacy_trigger_tf',))
    required = ('deposit_usdt', 'leverage', 'maker_fee', 'taker_fee', 'offsets', 'weights', 'mode', 'side', 'exit',
                'stop', 'slippage', 'reinvest')
    optional = ('pnl', 'next_open', 'max_resting_limits', 'pull_up', 'limit_entry_priority', 'limit_rounding', 'one_fill',
                'first_order_offset', 'stop_basis', 'stop_close', 'signal_stop', 'take_profits', 'break_even',
                'allow_entry_on_exit_bar')
    members(engine, 'engine', required, optional)
    try:
        validate_config(dict(engine, allow_entry_on_exit_bar=execution['allow_entry_on_exit_bar']))
    except (KeyError, TypeError, ValueError) as error:
        raise ValueError(f'engine: {error}') from error
    exit_kind = choice(engine['exit'], {'fixed': 'fixed', 'partial': 'partial', 'signal': 'signal',
                                       'sar5-pnl2.5': 'signal', 'sar5-close15-pnl0.7': 'signal',
                                       'indicator': 'signal'}, 'engine.exit')
    reinvest = finite_number(engine['reinvest'], 'engine.reinvest')
    if not 0 <= reinvest <= 1:
        raise ValueError('engine.reinvest: expected a fraction from 0 to 1')
    limit_rounding = engine.get('limit_rounding')
    if limit_rounding not in (None, 'floor'):
        raise ValueError(f'engine.limit_rounding: unsupported value {limit_rounding!r}')
    basis = engine.get('stop_basis', 'anchor_additive')
    if basis not in ('anchor_additive', 'last_fill_percent'):
        raise ValueError(f'engine.stop_basis: unsupported value {basis!r}')
    pnl = engine.get('pnl')
    if pnl is not None:
        finite_number(pnl, 'engine.pnl')
    max_resting = engine.get('max_resting_limits')
    if max_resting is not None:
        positive_integer(max_resting, 'engine.max_resting_limits')
    for key in ('deposit_usdt', 'leverage', 'maker_fee', 'taker_fee', 'slippage'):
        finite_number(engine[key], f'engine.{key}')
    if engine['stop'] is not None:
        finite_number(engine['stop'], 'engine.stop')
    for key in ('offsets', 'weights'):
        for index, item in enumerate(engine[key]):
            finite_number(item, f'engine.{key}[{index}]')
    options = {
        'budget': engine['deposit_usdt'], 'leverage': engine['leverage'],
        'maker_fee': engine['maker_fee'], 'taker_fee': engine['taker_fee'],
        'take_profit': pnl if exit_kind == 'fixed' else 0,
        'calculation': choice(execution['veles_calculation'], {'Candle': 'Candle', 'Full Candle': 'Full Candle'},
                              'execution.veles_calculation'),
        'side': choice(engine['side'], {1: 'LONG', -1: 'SHORT'}, 'engine.side'),
        'exit': exit_kind, 'next_open': flag(engine.get('next_open', False), 'engine.next_open'),
        'first_order_offset': engine.get('first_order_offset', 0), 'stop': engine['stop'],
        'reinvest': reinvest, 'slippage': engine['slippage'], 'stop_basis': basis,
        'stop_close': flag(engine.get('stop_close', False), 'engine.stop_close'),
        'signal_take_threshold': pnl if exit_kind == 'signal' else None,
        'signal_stop': engine.get('signal_stop'),
        'grid': {
            'offsets': engine['offsets'], 'weights': engine['weights'], 'mode': engine['mode'],
            'one_fill': flag(engine.get('one_fill', False), 'engine.one_fill'),
            'max_resting_limits': max_resting, 'pull_up': engine.get('pull_up'),
            'limit_entry_priority': engine.get('limit_entry_priority', 'pull_up'), 'limit_rounding': limit_rounding,
            'allow_entry_on_exit_bar': execution['allow_entry_on_exit_bar'],
        },
    }
    if exit_kind == 'partial':
        options['partial_exit'] = {'takes': engine['take_profits'], 'break_even': engine.get('break_even')}
    return options


def relocate_file(spec, source_directory, output_directory, path, extra=()):
    members(spec, path, ('path', 'sha256', *extra))
    if not isinstance(spec['path'], str) or not spec['path']:
        raise ValueError(f'{path}.path: expected a file path')
    digest = spec['sha256']
    if not isinstance(digest, str) or len(digest) != 64 or any(c not in '0123456789abcdef' for c in digest):
        raise ValueError(f'{path}.sha256: expected 64 lowercase hexadecimal characters')
    target = (source_directory / spec['path']).resolve()
    try:
        relocated = os.path.relpath(target, output_directory)
    except ValueError:
        # Windows cannot express a relative path to a different drive.
        relocated = str(target)
    return dict(spec, path=Path(relocated).as_posix())


def relocate_data(data, source_directory, output_directory, period):
    members(data, 'data', ('instrument', 'source_interval_minutes', 'trade', 'mark', 'funding', 'warm'),
            ('minute_start_ms', 'trade_ticks'))
    if type(data['source_interval_minutes']) is not int or data['source_interval_minutes'] != 1:
        raise ValueError('data.source_interval_minutes: expected 1')
    moved = dict(data, instrument=relocate_file(data['instrument'], source_directory, output_directory, 'data.instrument'))
    for key in ('trade', 'mark', 'funding'):
        if not isinstance(data[key], list):
            raise ValueError(f'data.{key}: expected a file list')
        moved[key] = [
            relocate_file(spec, source_directory, output_directory, f'data.{key}[{index}]')
            for index, spec in enumerate(data[key])
        ]
    if not isinstance(data['warm'], dict):
        raise ValueError('data.warm: expected an object keyed by target interval')
    moved['warm'] = {
        interval: relocate_file(spec, source_directory, output_directory, f'data.warm.{interval}',
                                ('source_interval_minutes',))
        for interval, spec in data['warm'].items()
    }
    if 'trade_ticks' in data:
        if not isinstance(data['trade_ticks'], list):
            raise ValueError('data.trade_ticks: expected a file list')
        minutes = set()
        moved['trade_ticks'] = []
        for index, spec in enumerate(data['trade_ticks']):
            field = f'data.trade_ticks[{index}]'
            relocated = relocate_file(spec, source_directory, output_directory, field, ('minute_ms',))
            minute = relocated['minute_ms']
            if (type(minute) is not int or minute % 60_000 != 0
                    or not period['start_ms'] <= minute < period['end_ms'] or minute in minutes):
                raise ValueError(f'{field}.minute_ms: expected a unique UTC minute within the replay period')
            minutes.add(minute)
            moved['trade_ticks'].append(relocated)
    return moved


def unique_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f'{key}: duplicate JSON field')
        result[key] = value
    return result


def convert(config, source_directory, output_directory):
    members(config, '$', ('schema_version', 'market', 'period', 'data', 'execution', 'engine', 'strategy',
                          'service_fee_model'))
    if type(config['schema_version']) is not int or config['schema_version'] != 1:
        raise ValueError('schema_version: unsupported Python format version')
    market = members(config['market'], 'market', ('symbol', 'contractType', 'settleCoin'), ('category',))
    if not isinstance(market['symbol'], str) or not market['symbol']:
        raise ValueError('market.symbol: expected a symbol')
    if market.get('category', 'linear') != 'linear' or market['contractType'] != 'LinearPerpetual' or market['settleCoin'] != 'USDT':
        raise ValueError('market: expected a Bybit linear USDT perpetual')
    period = members(config['period'], 'period', ('start_ms', 'end_ms'))
    try:
        validate_window(period['start_ms'], period['end_ms'])
    except (TypeError, ValueError) as error:
        raise ValueError(f'period: {error}') from error
    fees = members(config['service_fee_model'], 'service_fee_model', ('monthly_cap_usdt', 'positive_gross_share'))
    cap = finite_number(fees['monthly_cap_usdt'], 'service_fee_model.monthly_cap_usdt')
    share = finite_number(fees['positive_gross_share'], 'service_fee_model.positive_gross_share')
    if cap < 0:
        raise ValueError('service_fee_model.monthly_cap_usdt: expected a nonnegative number')
    if share < 0:
        raise ValueError('service_fee_model.positive_gross_share: expected a nonnegative number')
    converted = {
        'format': FORMAT, 'schema_version': 1, 'market': market, 'period': period,
        'data': relocate_data(config['data'], source_directory, output_directory, period),
        'options': convert_options(config['engine'], config['execution']),
        'strategy': convert_strategy(config['strategy'], config['execution'], config['engine']),
    }
    if cap or share:
        converted['service_fee_model'] = {'monthly_cap_usdt': cap, 'positive_gross_share': share}
    return converted


def publish(payload, output):
    temporary = None
    try:
        with tempfile.NamedTemporaryFile(dir=output.parent, suffix='.tmp', delete=False) as handle:
            temporary = Path(handle.name)
            handle.write(payload)
        # Windows rename rejects an existing destination; POSIX rename can replace it.
        if os.name == 'nt':
            os.rename(temporary, output)
        else:
            os.link(temporary, output)
    finally:
        if temporary is not None:
            temporary.unlink(missing_ok=True)


def migrate(source, output):
    source = source.resolve()
    # Resolve the directory only. Never follow a pre-existing output symlink.
    output = output.parent.resolve() / output.name
    try:
        config = json.loads(source.read_text(encoding='utf-8-sig'), object_pairs_hook=unique_object)
        converted = convert(config, source.parent, output.parent)
        payload = (json.dumps(converted, ensure_ascii=False, indent=2, allow_nan=False) + '\n').encode('utf-8')
        publish(payload, output)
    except (OSError, OverflowError, TypeError, ValueError) as error:
        raise ValueError(f'{source}: {error}') from error


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('source', type=Path)
    parser.add_argument('output', type=Path)
    args = parser.parse_args()
    try:
        migrate(args.source, args.output)
    except ValueError as error:
        parser.exit(1, f'{error}\n')


if __name__ == '__main__':
    main()
