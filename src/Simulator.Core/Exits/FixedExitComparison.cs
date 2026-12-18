using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Core.Exits;

public sealed record FixedExitComparison(FixedExitStudy Near, FixedExitStudy Far, PairedRetention PairedRetention);
