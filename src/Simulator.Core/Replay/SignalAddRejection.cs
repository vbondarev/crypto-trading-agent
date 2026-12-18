namespace Simulator.Core.Replay;

public sealed record SignalAddRejection(long TimeMs, int Order, double Threshold, double Price, double Quantity,
    double Notional, bool QuantityBelowMinimum, bool NotionalBelowMinimum);
