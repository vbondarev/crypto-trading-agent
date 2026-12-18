namespace Simulator.Core.Replay;

public sealed record ExitLeg(long TimeMs, string Reason, double Price, double Quantity,
    double Cost, double PricePnl, double EntryFee, double ExitFee, double Funding, double Net)
{
    public decimal? TradeTickTimeSeconds { get; init; }
}
