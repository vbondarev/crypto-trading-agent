namespace Simulator.Core.Replay;

public sealed record GridEvent(string Kind, long TimeMs, int? Order = null, double? RawPrice = null,
    double? Price = null, double? Quantity = null, double? Fee = null, double? Reference = null,
    bool? Rejected = null, string? Decision = null, bool? Ambiguous = null, long? SignalMs = null,
    long? BarStartMs = null, double? PullUpPrice = null, double? FundingPayment = null)
{
    public decimal? TradeTickTimeSeconds { get; init; }
    public bool? StopHit { get; init; }
    public ExitLeg? Leg { get; init; }
}
