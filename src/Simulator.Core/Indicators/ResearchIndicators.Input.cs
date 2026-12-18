using Simulator.Core.History;

namespace Simulator.Core.Indicators;

internal static partial class ResearchIndicators
{
    internal sealed class Input(IReadOnlyList<HistoryBar> bars, int intervalMinutes)
    {
        internal IReadOnlyList<HistoryBar> Bars { get; } = bars;
        internal int IntervalMinutes { get; } = intervalMinutes;
        internal double[] Close => field ??= Bars.Select(bar => bar.Prices.Close).ToArray();
        internal double?[] Closes => field ??= Close.Select(value => (double?)value).ToArray();
    }
}
