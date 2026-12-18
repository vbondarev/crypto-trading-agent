using System.Globalization;

namespace Simulator.Core.Replay;

// Эталон компенсирует потери при округлении суммы, в том числе для чисел разных знаков.
internal struct CompensatedSum
{
    private double sum;
    private double correction;

    internal readonly double Value => correction != 0 && double.IsFinite(correction) ? sum + correction : sum;

    internal void Add(double value)
    {
        var next = sum + value;
        correction += Math.Abs(sum) >= Math.Abs(value) ? (sum - next) + value : (value - next) + sum;
        sum = next;
    }
}
