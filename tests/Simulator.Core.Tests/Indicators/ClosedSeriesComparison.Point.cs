using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;
using Simulator.Core.Tests.Replay;

namespace Simulator.Core.Tests.Indicators;

internal static partial class ClosedSeriesComparison
{
    private readonly record struct Point(long Time, string Label);
}
