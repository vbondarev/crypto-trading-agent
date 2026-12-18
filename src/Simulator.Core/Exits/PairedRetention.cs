using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Core.Exits;

public sealed record PairedRetention(FixedExitRetentionPair CommonClosedSignals, FixedExitRetentionPair CommonStrongSignals);
