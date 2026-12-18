using Simulator.Core.Signals;

namespace Simulator.Core.Tests.Signals;

internal sealed record ExpectedSignalStage(long[] Events, SignalStageCoverage Coverage);
