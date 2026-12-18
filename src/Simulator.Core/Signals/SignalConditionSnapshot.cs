using Simulator.Core.Indicators;

namespace Simulator.Core.Signals;

public sealed record SignalConditionSnapshot(SignalOperandSnapshot Left, SignalOperator Operator, SignalOperandSnapshot Right,
    bool? Matched, SignalOperandSnapshot? PreviousLeft = null, SignalOperandSnapshot? PreviousRight = null);
