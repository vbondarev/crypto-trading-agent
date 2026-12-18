using Simulator.Core.Indicators;

namespace Simulator.Core.Signals;

public sealed record SignalGroupClock(SignalGroupClockMode Mode, IReadOnlyList<int>? Intervals = null);
