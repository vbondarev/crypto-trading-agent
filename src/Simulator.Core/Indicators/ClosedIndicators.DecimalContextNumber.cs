using System.Globalization;
using System.Numerics;
using Simulator.Core.History;
using Simulator.Core.Replay;

namespace Simulator.Core.Indicators;

internal static partial class ClosedIndicators
{
    // Reference decimal arithmetic sums positive prices with 28 significant digits and half-even rounding.
    private readonly record struct DecimalContextNumber(BigInteger Coefficient, int Exponent)
    {
        internal static DecimalContextNumber FromDouble(double value)
        {
            var text = value.ToString("R", CultureInfo.InvariantCulture);
            var exponentIndex = text.AsSpan().IndexOfAny('E', 'e');
            var mantissa = exponentIndex >= 0 ? text.AsSpan(0, exponentIndex) : text.AsSpan();
            var exponent = exponentIndex >= 0 ? int.Parse(text.AsSpan(exponentIndex + 1), CultureInfo.InvariantCulture) : 0;
            var dot = mantissa.IndexOf('.');
            if (dot < 0)
            {
                return new(BigInteger.Parse(mantissa, CultureInfo.InvariantCulture), exponent);
            }

            Span<char> digits = stackalloc char[mantissa.Length - 1];
            mantissa[..dot].CopyTo(digits);
            mantissa[(dot + 1)..].CopyTo(digits[dot..]);
            return new(BigInteger.Parse(digits, CultureInfo.InvariantCulture), exponent - (mantissa.Length - dot - 1));
        }

        internal DecimalContextNumber Add(DecimalContextNumber other)
        {
            var scale = Math.Min(Exponent, other.Exponent);
            var coefficient = AtScale(scale) + other.AtScale(scale);
            var excess = coefficient.ToString(CultureInfo.InvariantCulture).Length - 28;
            if (excess <= 0)
            {
                return new(coefficient, scale);
            }

            var divisor = BigInteger.Pow(10, excess);
            var rounded = BigInteger.DivRem(coefficient, divisor, out var remainder);
            var twiceRemainder = remainder * 2;
            if (twiceRemainder > divisor || (twiceRemainder == divisor && !rounded.IsEven))
            {
                rounded++;
            }

            return new(rounded, scale + excess);
        }

        internal int CompareTo(DecimalContextNumber other)
        {
            var scale = Math.Min(Exponent, other.Exponent);
            return AtScale(scale).CompareTo(other.AtScale(scale));
        }

        private BigInteger AtScale(int scale) => Coefficient * BigInteger.Pow(10, Exponent - scale);
    }
}
