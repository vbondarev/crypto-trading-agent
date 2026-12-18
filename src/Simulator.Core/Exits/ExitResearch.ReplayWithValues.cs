using Simulator.Core.Replay;

namespace Simulator.Core.Exits;

public static partial class ExitResearch
{
    private sealed record ReplayWithValues(double Net, double Fees, double Funding, int Missed, bool Open, int Cancellations,
        int AmbiguousEntries, int RejectedEntries, int RejectedTakes, int RejectedAdds, int PartialFills, int SignalStopExits,
        int BreakEvenExits, int BlockedTakeSignals, int StopsAfterBlockedTake, ReplayStatistics Statistics,
        MeasuredTrade[] Trades, IReadOnlyList<ReplayEquityPoint> Curve);
}
