"""Flexible comparisons synchronized at the union of argument candle closes."""
from bisect import bisect_right
from functools import partial
import json
import math
from .indicators import MINUTE, aggregate, ema, iso, rsi, mfi, macd_trend, psar
from .research_indicators import calculate as calculate_research_indicator


_CROSS_OPERATORS = ('cross_up', 'cross_down')


class ClosedSeries:
    def __init__(self, rows, warm):
        self.rows, self.warm = rows, warm
        self.bars, self.values = {}, {}

    def candles(self, tf):
        if tf not in self.bars:
            current = aggregate(self.rows, tf)
            if not current:
                raise ValueError('No complete candles at interval '+str(tf))
            history = self.warm.get(tf, [])
            lookup = {b[0]: b for b in current}
            for bar in history:
                if bar[0] in lookup and bar != lookup[bar[0]]:
                    raise ValueError('Warm-up overlaps a different OHLCV candle')
            bars = [b for b in history if b[0] < current[0][0]] + current
            if any(b[0]-a[0] != tf*MINUTE for a,b in zip(bars,bars[1:])):
                raise ValueError('Gap in indicator warm-up')
            self.bars[tf] = bars
        return self.bars[tf]

    def series(self, arg):
        key = json.dumps({k:v for k,v in arg.items() if k != 'shift'},sort_keys=True)
        if key not in self.values:
            if arg.get('method') != 'closed':
                raise ValueError('Forming-candle indicators are unsupported')
            if not isinstance(arg['tf'],int) or arg['tf']<=0:
                raise ValueError('Interval must be positive integer minutes')
            for parameter in ('period','fast','slow'):
                if parameter in arg and (not isinstance(arg[parameter],int) or arg[parameter]<1):
                    raise ValueError('Invalid indicator length: '+parameter)
            tf = arg['tf']; bars = self.candles(tf); close = [b[4] for b in bars]
            name = arg['name']
            if name == 'Candle':
                index = {'OPEN':1,'HIGH':2,'LOW':3,'CLOSE':4,'VOLUME':5,'TURNOVER':6}[arg['source']]
                values = [b[index] for b in bars]
            elif name == 'Relative Strength Index': values = rsi(close,arg['period'])
            elif name == 'Money Flow Index': values = mfi(bars,arg['period'])
            elif name == 'MACD (Trend)': values = macd_trend(close,arg['fast'],arg['slow'],arg['period'])
            elif name == 'Parabolic SAR': values = psar(bars,arg['start'],arg['increment'],arg['maximum'])
            elif name == 'Exponential Moving Average': values = ema(close,arg['period'])
            else: values = calculate_research_indicator(arg, bars, close)
            self.values[key] = ([b[0]+tf*MINUTE for b in bars],values)
        return self.values[key]

    def at(self, arg, timestamp):
        if arg['name'] == 'Constant':
            return arg['value']
        ends, values = self.series(arg)
        return _value_at(ends, values, arg.get('shift', 0), timestamp)


def _value_at(ends, values, shift, timestamp):
    index = bisect_right(ends, timestamp) - 1 - shift
    return values[index] if index >= 0 else None


def evaluate_condition(condition, timestamp, source):
    left_at = partial(source.at, condition['left'])
    right_at = partial(source.at, condition['right'])
    return _evaluate_at(condition['operator'], timestamp, left_at, right_at) is True


def _comparison_state(operator, a, b, previous=None):
    if a is None or b is None or not math.isfinite(a) or not math.isfinite(b):
        return None
    if operator == 'lt': return a < b
    if operator == 'gt': return a > b
    if operator in _CROSS_OPERATORS:
        previous_left, previous_right = previous
        if (previous_left is None or previous_right is None
                or not math.isfinite(previous_left) or not math.isfinite(previous_right)):
            return None
        if operator == 'cross_up':
            return previous_left <= previous_right and a > b
        return previous_left >= previous_right and a < b
    raise ValueError('Unsupported comparison: '+operator)


def _evaluate_at(operator, timestamp, left_at, right_at):
    # The instant before a close still has the old closed-candle values. At mixed
    # timeframes only the argument that closes on this boundary can change.
    previous = None
    if operator in _CROSS_OPERATORS:
        previous = left_at(timestamp - 1), right_at(timestamp - 1)
    return _comparison_state(operator, left_at(timestamp), right_at(timestamp), previous)


def _prepare_argument(arg, source, intervals):
    if arg['name'] == 'Constant':
        return lambda _timestamp: arg['value']
    shift = arg.get('shift', 0)
    if not isinstance(shift, int) or shift < 0:
        raise ValueError('Shift must be a non-negative integer')
    ends, values = source.series(arg)
    intervals.add(arg['tf'])
    return partial(_value_at, ends, values, shift)


def _prepare_condition(condition, source, intervals):
    left_at = _prepare_argument(condition['left'], source, intervals)
    right_at = _prepare_argument(condition['right'], source, intervals)
    return partial(_evaluate_at, condition['operator'], left_at=left_at, right_at=right_at)


def validate_group_schedules(groups, schedules):
    """Validate one clock per AND group, in the same order as the conditions."""
    if not isinstance(schedules, list) or len(schedules) != len(groups):
        raise ValueError('Expected one schedule per group')
    for spec in schedules:
        if not isinstance(spec, dict):
            raise ValueError('Group schedule must be an object')
        mode = spec.get('mode')
        if mode == 'argument_closes' and set(spec) == {'mode'}:
            continue
        if mode == 'fixed_closes' and set(spec) == {'mode', 'intervals'}:
            intervals = spec['intervals']
            if (isinstance(intervals, list) and intervals
                    and all(type(tf) is int and tf > 0 for tf in intervals)
                    and len(set(intervals)) == len(intervals)):
                continue
        raise ValueError('Invalid group schedule: '+repr(spec))


def _evaluation_intervals(argument_intervals, schedule, legacy_tf, group_schedules):
    if schedule == 'per_group':
        return [spec['intervals'] if spec['mode'] == 'fixed_closes' else intervals
                for intervals, spec in zip(argument_intervals, group_schedules)]
    if schedule == 'legacy_trigger_only':
        if type(legacy_tf) is not int or legacy_tf <= 0:
            raise ValueError('Legacy trigger interval must be a positive integer')
        shared = {legacy_tf}
    else:
        shared = set().union(*argument_intervals)
    return [shared] * len(argument_intervals)


def describe_signal_checks(groups, source, start, end, timestamp, schedule,
                           *, legacy_tf=None, group_schedules=None):
    """Show the last scheduled check for each filter group at or before a minute."""
    arguments = [
        {condition[side]['tf'] for condition in group for side in ('left', 'right')
         if condition[side]['name'] != 'Constant'}
        for group in groups
    ]
    clocks = _evaluation_intervals(arguments, schedule, legacy_tf, group_schedules)
    cutoff = min(timestamp, end - 1)
    result = []
    for number, (group, intervals) in enumerate(zip(groups, clocks), start=1):
        last_check = None
        for interval in intervals:
            width = interval * MINUTE
            bars = source.candles(interval)
            index = bisect_right(bars, cutoff - width, key=lambda bar: bar[0]) - 1
            if index >= 0:
                close_time = bars[index][0] + width
                if close_time >= start and (last_check is None or close_time > last_check):
                    last_check = close_time
        filters = []
        for condition in group:
            left = _describe_argument(condition['left'], source, last_check)
            right = _describe_argument(condition['right'], source, last_check)
            operator = condition['operator']
            details = dict(left=left, operator=operator, right=right, matched=None)
            if last_check is not None:
                previous = None
                if operator in _CROSS_OPERATORS:
                    previous_left = _describe_argument(condition['left'], source, last_check - 1)
                    previous_right = _describe_argument(condition['right'], source, last_check - 1)
                    details.update(previous_left=previous_left, previous_right=previous_right)
                    previous = previous_left['value'], previous_right['value']
                details['matched'] = _comparison_state(operator, left['value'], right['value'], previous)
            filters.append(details)
        result.append(dict(group=number, intervals_minutes=sorted(intervals),
                           checked_at_utc=iso(last_check) if last_check is not None else None,
                           checked_at_event=last_check == timestamp,
                           matched=_group_state(f['matched'] for f in filters),
                           filters=filters))
    return dict(schedule=schedule, groups=result)


def _describe_argument(arg, source, timestamp):
    value = candle_close = None
    if arg['name'] == 'Constant':
        value = arg['value']
    elif timestamp is not None:
        ends, values = source.series(arg)
        index = bisect_right(ends, timestamp) - 1 - arg.get('shift', 0)
        if index >= 0:
            value, candle_close = values[index], iso(ends[index])
    return dict(parameters=dict(arg), value=value if value is not None and math.isfinite(value) else None,
                candle_close_utc=candle_close)


def _group_state(states):
    unresolved = False
    for state in states:
        if state is False:
            return False
        if state is None:
            unresolved = True
    return None if unresolved else True


def signal_events(groups, source, start, end, schedule='union_closes', legacy_tf=None,
                  group_schedules=None, *, coverage=None):
    """One event for simultaneous closes; never use a forming/future candle.

    Strict inequalities remain states until the argument next closes. Crosses
    are events on a close that changes the relation of the two operands. This
    scheduler does not claim platform parity for arbitrary named signal types.
    Indicator series are resolved during setup and reused at each clock event.
    """
    if schedule not in ('union_closes','legacy_trigger_only','per_group'):
        raise ValueError('Unknown evaluation schedule')
    if not groups or any(not group for group in groups):
        raise ValueError('Empty filter group would permit unconditional entries')
    if schedule == 'per_group':
        validate_group_schedules(groups,group_schedules)
    elif group_schedules is not None:
        raise ValueError('Group schedules require per_group mode')
    prepared_groups = []
    argument_intervals = []
    for group in groups:
        intervals = set()
        prepared_groups.append([_prepare_condition(condition, source, intervals)
                                for condition in group])
        argument_intervals.append(intervals)

    evaluation_intervals = _evaluation_intervals(
        argument_intervals, schedule, legacy_tf, group_schedules,
    )

    def close_times(intervals):
        return {b[0]+tf*MINUTE for tf in intervals for b in source.candles(tf)
                if start <= b[0]+tf*MINUTE < end}

    groups_coverage = []
    events = set()
    times_by_clock = {}
    for group, intervals in zip(prepared_groups, evaluation_intervals):
        clock = frozenset(intervals)
        if clock not in times_by_clock:
            times_by_clock[clock] = close_times(intervals)
        times = times_by_clock[clock]
        unresolved = 0
        for t in times:
            state = _group_state(matches(t) for matches in group)
            if state is True:
                events.add(t)
            elif state is None:
                unresolved += 1
        groups_coverage.append(dict(checked=len(times), undefined=unresolved))
    if coverage is not None:
        coverage.update(
            status=('INCOMPLETE' if any(g['undefined'] or not g['checked'] for g in groups_coverage)
                    else 'COMPLETE'),
            groups=groups_coverage,
        )
    return events
