namespace Simulator.Core.Replay;

public sealed record ClosedTrade(long EntryMs, long ExitMs, string Side, string Reason, int FilledOrders,
    double EntryPrice, double ExitPrice, double Quantity, double PricePnl, double EntryFee, double ExitFee, double Net)
{
    public double Funding { get; init; }
    public IReadOnlyList<ExitLeg> ExitLegs { get; init; } = [];
}
