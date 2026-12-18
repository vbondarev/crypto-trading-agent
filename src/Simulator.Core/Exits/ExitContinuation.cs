namespace Simulator.Core.Exits;

public sealed record ExitContinuation(string ReferenceStatus, double? ReferencePeakUsdt, double? ReferencePnlAtExitUsdt,
    double? MissedContinuationObservedUsdt, double? MissedContinuationUsdt, bool? StrongContinuation);
