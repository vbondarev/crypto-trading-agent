using Simulator.Core.History;
using Simulator.Core.Veles;

namespace Simulator.Core.Replay;

public static partial class ReplayEngine
{
    private readonly record struct Position(ReplayGrid Plan, long EntryMs, long FundingSince, double Cost,
        double Quantity, double EntryFee, int Filled, int ActiveEnd, double LastFill,
        double Funding = 0, bool TakeSignalBlocked = false, List<ExitLeg>? Legs = null,
        double PartialNet = 0, double? BreakEven = null)
    {
        internal double Average => Cost / Quantity;
        internal int CompletedTakes => Legs?.Count ?? 0;
    }
}
