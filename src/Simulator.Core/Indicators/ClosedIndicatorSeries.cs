using System.Collections.Concurrent;
using Simulator.Core.History;
using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Core.Indicators;

public sealed class ClosedIndicatorSeries
{
    private readonly long[] closeTimes;

    internal ClosedIndicatorSeries(long[] closeTimes, double?[] values)
    {
        this.closeTimes = closeTimes;
        CloseTimes = Array.AsReadOnly(closeTimes);
        Values = Array.AsReadOnly(values);
    }

    public IReadOnlyList<long> CloseTimes { get; }
    public IReadOnlyList<double?> Values { get; }

    public double? ValueAt(long timeMs, int shift = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(shift);
        var index = IndexAt(timeMs, shift);
        return index >= 0 ? Values[index] : null;
    }

    internal int IndexAt(long timeMs, int shift)
    {
        var match = Array.BinarySearch(closeTimes, timeMs);
        return (match >= 0 ? match : ~match - 1) - shift;
    }
}
