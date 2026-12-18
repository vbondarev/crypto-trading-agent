namespace Simulator.Core.Replay;

public sealed record SeriesResult(string Side, IReadOnlyList<ClosedTrade> Trades, IReadOnlyList<SignalOutcome> Signals,
    OpenPosition? Position, double Fees, double Realized, double TotalNet, IReadOnlyList<MinuteState> Minutes,
    int Missed, int SameBarReentriesBlocked)
{
    public double Funding { get; init; }
    public double FinalBudget { get; init; }
    public PendingEntry? Pending { get; init; }
    public int PullUpCancellations { get; init; }
    public int AmbiguousLimitEntries { get; init; }
    public IReadOnlyList<GridRejection> RejectedOrders { get; init; } = [];
    public IReadOnlyList<DeferredAction> DeferredActions { get; init; } = [];
    public IReadOnlyList<PendingCancellation> SignalExitCancellations { get; init; } = [];
    public IReadOnlyList<SignalAddRejection> RejectedAdds { get; init; } = [];
    public int BlockedTakeSignals { get; init; }
    public int StopsAfterBlockedTake { get; init; }
    public int SignalStopExits { get; init; }
    public int PartialTakeFills { get; init; }
    public int RejectedTakeLevels { get; init; }
    public int BreakEvenExits { get; init; }
}
