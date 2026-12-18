using Simulator.Core.History;
using Simulator.Core.Indicators;

namespace Simulator.Core.Signals;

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
