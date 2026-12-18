using System.Globalization;
using Simulator.Core.Replay;

namespace Simulator.Core.Veles;

public static partial class VelesComparison
{
    private sealed record Difference(DateTimeOffset At, DateTimeOffset Entry, string Kind, string[] Fields,
        PlatformDeal? Veles, LocalDeal? Local);
}
