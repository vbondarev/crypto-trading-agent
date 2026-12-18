using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using Simulator.Core.Replay;

namespace Simulator.Core.Veles;

public static partial class VelesComparison
{
    private sealed record RoundingEvidence(VelesRounding Requested, VelesRounding Selected, string Status, int ComparedClosedDeals,
        IReadOnlyDictionary<string, int> Matches)
    {
        internal object Projection() => new
        {
            Requested = Name(Requested), Selected = Name(Selected), Status, ComparedClosedDeals, Matches,
        };
    }
}
