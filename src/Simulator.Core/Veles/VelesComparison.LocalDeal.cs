using System.Globalization;
using Simulator.Core.Replay;

namespace Simulator.Core.Veles;

public static partial class VelesComparison
{
    private sealed record LocalDeal(DateTimeOffset Entry, DateTimeOffset? Exit, string? Reason, int Filled);
}
