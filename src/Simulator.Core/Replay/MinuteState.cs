namespace Simulator.Core.Replay;

public readonly record struct MinuteState(long TimeMs, double Equity, double Realized, double Quantity, double MarkPrice)
{
    public double Funding { get; init; }
    public double Budget { get; init; }
    public int FilledOrders { get; init; }
    public int ActiveOrders { get; init; }
}
