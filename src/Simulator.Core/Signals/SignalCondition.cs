namespace Simulator.Core.Signals;

public sealed record SignalCondition(SignalOperand Left, SignalOperator Operator, SignalOperand Right);
