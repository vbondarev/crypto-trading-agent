using Simulator.Core.Indicators;

namespace Simulator.Core.Signals;

public sealed record SignalOperand(ClosedIndicatorSpec Spec, int Shift = 0);
