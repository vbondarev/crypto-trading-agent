using Simulator.Core.Indicators;

namespace Simulator.Core.Signals;

public sealed record SignalOperandSnapshot(SignalOperand Argument, double? Value, long? CandleCloseMs);
