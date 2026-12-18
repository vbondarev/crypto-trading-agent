using System.Globalization;
using Simulator.Core.Replay;

namespace Simulator.Core.Veles;

public static partial class VelesComparison
{
    private sealed record Journal(Dictionary<string, object?> Fields, RoundingEvidence Rounding, double? Drawdown,
        Difference? Difference);
}
