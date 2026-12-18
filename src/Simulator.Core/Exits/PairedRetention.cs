namespace Simulator.Core.Exits;

public sealed record PairedRetention(FixedExitRetentionPair CommonClosedSignals, FixedExitRetentionPair CommonStrongSignals);
