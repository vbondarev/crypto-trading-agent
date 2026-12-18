namespace Simulator.Core.Replay;

public sealed record OpenPosition(long EntryMs, double EntryPrice, double Quantity, double Net)
{
    public double EntryFee { get; init; }
    public double Funding { get; init; }
    public int FilledOrders { get; init; } = 1;
    public double? NextOrderPrice { get; init; }
    public int ActiveOrders { get; init; }
    public double RemainingCost { get; init; }
    public double RealizedPartialNet { get; init; }
    public double? BreakEvenPrice { get; init; }
    public bool AveragingCancelled { get; init; }
    public IReadOnlyList<ExitLeg> ExitLegs { get; init; } = [];
}
