using Simulator.Core.Indicators;

namespace Simulator.Core.Signals;

public sealed record SignalStageCoverage(string Status, IReadOnlyList<SignalGroupCoverage> Groups);
