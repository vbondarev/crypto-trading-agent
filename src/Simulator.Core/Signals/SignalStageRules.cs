using Simulator.Core.Indicators;

namespace Simulator.Core.Signals;

public sealed record SignalStageRules(SignalCondition[][] Groups, SignalGroupClock[]? Clocks = null);
