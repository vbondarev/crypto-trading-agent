namespace Simulator.Core.Replay;

public sealed record PendingEntry(long SignalMs, double Reference, double LimitPrice, double Quantity, double? PullUpPrice);
