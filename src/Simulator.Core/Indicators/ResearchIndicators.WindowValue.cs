using Simulator.Core.History;
using Simulator.Core.Replay;

namespace Simulator.Core.Indicators;

internal static partial class ResearchIndicators
{
    private delegate double WindowValue(ReadOnlySpan<double?> window);
}
