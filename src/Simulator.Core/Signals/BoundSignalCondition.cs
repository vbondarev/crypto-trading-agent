using Simulator.Core.History;
using Simulator.Core.Indicators;

namespace Simulator.Core.Signals;

internal readonly record struct BoundSignalCondition(BoundSignalOperand Left, SignalOperator Operator, BoundSignalOperand Right)
{
    private bool IsCross => Operator is SignalOperator.CrossUp or SignalOperator.CrossDown;

    internal bool? StateAt(long timeMs)
    {
        var left = Left.ValueAt(timeMs);
        var right = Right.ValueAt(timeMs);
        return IsCross
            ? Compare(left, right, Left.ValueAt(timeMs - 1), Right.ValueAt(timeMs - 1))
            : Compare(left, right);
    }

    internal SignalConditionSnapshot Describe(long? timeMs)
    {
        var left = Left.Describe(timeMs);
        var right = Right.Describe(timeMs);
        if (timeMs is not { } stamp)
        {
            return new(left, Operator, right, null);
        }

        if (!IsCross)
        {
            return new(left, Operator, right, Compare(left.Value, right.Value));
        }

        var previousLeft = Left.Describe(stamp - 1);
        var previousRight = Right.Describe(stamp - 1);
        return new(left, Operator, right, Compare(left.Value, right.Value, previousLeft.Value, previousRight.Value),
            previousLeft, previousRight);
    }

    private bool? Compare(double? left, double? right, double? previousLeft = null, double? previousRight = null)
    {
        if (!IsFinite(left) || !IsFinite(right))
        {
            return null;
        }

        return Operator switch
        {
            SignalOperator.LessThan => left < right,
            SignalOperator.GreaterThan => left > right,
            SignalOperator.CrossUp when IsFinite(previousLeft) && IsFinite(previousRight) => previousLeft <= previousRight && left > right,
            SignalOperator.CrossDown when IsFinite(previousLeft) && IsFinite(previousRight) => previousLeft >= previousRight && left < right,
            _ => null,
        };
    }

    private static bool IsFinite(double? value) => value is { } number && double.IsFinite(number);
}
