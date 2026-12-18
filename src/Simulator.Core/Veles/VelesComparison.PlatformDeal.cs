using System.Globalization;
using Simulator.Core.Replay;

namespace Simulator.Core.Veles;

public static partial class VelesComparison
{
    private sealed record PlatformDeal(VelesJournalRow Raw, DateTimeOffset Entry, DateTimeOffset Exit, int Filled, ReplayDecimal? Net);
}
