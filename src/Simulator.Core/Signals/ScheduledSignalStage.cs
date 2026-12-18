using Simulator.Core.History;
using Simulator.Core.Indicators;

namespace Simulator.Core.Signals;

public sealed class ScheduledSignalStage
{
    private readonly BoundSignalGroup[] groups;

    internal ScheduledSignalStage(SignalScheduleMode mode, BoundSignalGroup[] groups)
    {
        Mode = mode;
        this.groups = groups;
        var events = new SortedSet<long>();
        var coverage = new SignalGroupCoverage[groups.Length];
        for (var i = 0; i < groups.Length; i++)
        {
            var group = groups[i];
            var undefined = 0;
            foreach (var time in group.Times)
            {
                var state = group.StateAt(time);
                if (state is true)
                {
                    events.Add(time);
                }
                else if (state is null)
                {
                    undefined++;
                }
            }
            coverage[i] = new(group.Times.Length, undefined);
        }

        Events = Array.AsReadOnly(events.ToArray());
        var status = coverage.Any(group => group.Checked == 0 || group.Undefined > 0) ? CoverageCode.Incomplete : CoverageCode.Complete;
        Coverage = new(status, Array.AsReadOnly(coverage));
    }

    public SignalScheduleMode Mode { get; }
    public IReadOnlyList<long> Events { get; }
    public SignalStageCoverage Coverage { get; }

    internal SignalStageSnapshot Describe(long timeMs) => new(Mode,
        groups.Select((group, i) => group.Describe(i + 1, timeMs)).ToArray());
}

internal sealed record BoundSignalGroup(int[] Intervals, long[] Times, BoundSignalCondition[] Conditions)
{
    internal bool? StateAt(long timeMs)
    {
        var unresolved = false;
        foreach (var condition in Conditions)
        {
            var state = condition.StateAt(timeMs);
            if (state is false)
            {
                return false;
            }

            unresolved |= state is null;
        }
        return unresolved ? null : true;
    }

    internal SignalGroupSnapshot Describe(int number, long timeMs)
    {
        var index = Array.BinarySearch(Times, timeMs);
        if (index < 0)
        {
            index = ~index - 1;
        }

        long? checkedAt = index < 0 ? null : Times[index];
        var filters = Conditions.Select(condition => condition.Describe(checkedAt)).ToArray();
        bool? matched = filters.Any(filter => filter.Matched is false) ? false
            : filters.Any(filter => filter.Matched is null) ? null : true;
        return new(number, Array.AsReadOnly(Intervals), checkedAt, checkedAt == timeMs, matched, filters);
    }
}

internal readonly record struct BoundSignalOperand(SignalOperand Argument, ClosedIndicatorSeries? Series)
{
    internal double? ValueAt(long timeMs) => Series is { } series
        ? series.ValueAt(timeMs, Argument.Shift)
        : Argument.Spec.Constant;

    internal SignalOperandSnapshot Describe(long? timeMs)
    {
        if (Series is null)
        {
            return new(Argument, Finite(Argument.Spec.Constant), null);
        }

        var index = timeMs is { } stamp ? Series.IndexAt(stamp, Argument.Shift) : -1;
        return index >= 0
            ? new(Argument, Finite(Series.Values[index]), Series.CloseTimes[index])
            : new(Argument, null, null);
    }

    private static double? Finite(double? value) => value is { } number && double.IsFinite(number) ? number : null;
}

internal readonly record struct BoundSignalCondition(BoundSignalOperand Left, SignalOperator Operator, BoundSignalOperand Right)
{
    private bool IsCross => Operator is SignalOperator.CrossUp or SignalOperator.CrossDown;

    internal bool? StateAt(long timeMs)
    {
        var left = Left.ValueAt(timeMs);
        var right = Right.ValueAt(timeMs);
        return IsCross
            ? Compare(left, right, Left.ValueAt(timeMs - 1), Right.ValueAt(timeMs - 1))
            : Compare(left, right);
    }

    internal SignalConditionSnapshot Describe(long? timeMs)
    {
        var left = Left.Describe(timeMs);
        var right = Right.Describe(timeMs);
        if (timeMs is not { } stamp)
        {
            return new(left, Operator, right, null);
        }

        if (!IsCross)
        {
            return new(left, Operator, right, Compare(left.Value, right.Value));
        }

        var previousLeft = Left.Describe(stamp - 1);
        var previousRight = Right.Describe(stamp - 1);
        return new(left, Operator, right, Compare(left.Value, right.Value, previousLeft.Value, previousRight.Value),
            previousLeft, previousRight);
    }

    private bool? Compare(double? left, double? right, double? previousLeft = null, double? previousRight = null)
    {
        if (!IsFinite(left) || !IsFinite(right))
        {
            return null;
        }

        return Operator switch
        {
            SignalOperator.LessThan => left < right,
            SignalOperator.GreaterThan => left > right,
            SignalOperator.CrossUp when IsFinite(previousLeft) && IsFinite(previousRight) => previousLeft <= previousRight && left > right,
            SignalOperator.CrossDown when IsFinite(previousLeft) && IsFinite(previousRight) => previousLeft >= previousRight && left < right,
            _ => null,
        };
    }

    private static bool IsFinite(double? value) => value is { } number && double.IsFinite(number);
}
