using Simulator.Core.History;
using Simulator.Core.Indicators;

namespace Simulator.Core.Signals;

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
