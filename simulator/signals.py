"""Flexible comparisons synchronized at the union of argument candle closes."""
import bisect
import json
import math
from .indicators import MINUTE, aggregate, ema, rsi, mfi, macd_trend, psar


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
            else: raise ValueError('Unsupported indicator: '+name)
            self.values[key] = ([b[0]+tf*MINUTE for b in bars],values)
        return self.values[key]

    def at(self, arg, timestamp):
        if arg['name'] == 'Constant':
            return arg['value']
        ends, values = self.series(arg)
        i = bisect.bisect_right(ends,timestamp)-1-arg.get('shift',0)
        return values[i] if i >= 0 else None


def evaluate_condition(condition, timestamp, source):
    a, b = source.at(condition['left'],timestamp), source.at(condition['right'],timestamp)
    if a is None or b is None or not math.isfinite(a) or not math.isfinite(b):
        return False
    operator = condition['operator']
    if operator == 'lt': return a < b
    if operator == 'gt': return a > b
    raise ValueError('Unsupported comparison: '+operator)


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


def signal_events(groups, source, start, end, schedule='union_closes', legacy_tf=None, group_schedules=None):
    """One event for simultaneous closes; never use a forming/future candle.

    Comparisons remain states until the argument next closes, rather than
    becoming momentary pulses at the slowest timeframe close. This event
    scheduler does not claim platform parity for arbitrary named signal types.
    """
    if schedule not in ('union_closes','legacy_trigger_only','per_group'):
        raise ValueError('Unknown evaluation schedule')
    if not groups or any(not group for group in groups):
        raise ValueError('Empty filter group would permit unconditional entries')
    if schedule == 'per_group':
        validate_group_schedules(groups,group_schedules)
    elif group_schedules is not None:
        raise ValueError('Group schedules require per_group mode')
    argument_intervals = []
    for group in groups:
        intervals = set()
        for condition in group:
            for side in ('left','right'):
                arg = condition[side]
                if arg['name'] != 'Constant':
                    if not isinstance(arg.get('shift',0),int) or arg.get('shift',0)<0:
                        raise ValueError('Shift must be a non-negative integer')
                    source.series(arg)
                    intervals.add(arg['tf'])
        argument_intervals.append(intervals)

    def close_times(intervals):
        return {b[0]+tf*MINUTE for tf in intervals for b in source.candles(tf)
                if start <= b[0]+tf*MINUTE < end}

    if schedule == 'per_group':
        events = set()
        for group, spec, intervals in zip(groups,group_schedules,argument_intervals):
            if spec['mode'] == 'fixed_closes':
                intervals = spec['intervals']
            events.update(t for t in close_times(intervals)
                          if all(evaluate_condition(c,t,source) for c in group))
        return events
    if schedule == 'legacy_trigger_only':
        if type(legacy_tf) is not int or legacy_tf <= 0:
            raise ValueError('Legacy trigger interval must be a positive integer')
        intervals = {legacy_tf}
    else:
        intervals = set().union(*argument_intervals)
    times = close_times(intervals)
    return {t for t in times if any(all(evaluate_condition(c,t,source) for c in group) for group in groups)}
