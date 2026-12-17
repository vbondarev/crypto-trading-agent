using System.Globalization;
using System.Numerics;

namespace Simulator.Core.Replay;

internal readonly record struct ReplayDecimal(BigInteger Coefficient, int Exponent) : IComparable<ReplayDecimal>
{
    private const int Precision = 28;

    internal static ReplayDecimal FromDouble(double value) => FromText(value.ToString("R", CultureInfo.InvariantCulture));

    internal static ReplayDecimal FromText(string text)
    {
        text = text.Trim();
        var exponentAt = text.AsSpan().IndexOfAny('e', 'E');
        var mantissa = exponentAt < 0 ? text : text[..exponentAt];
        var exponent = exponentAt < 0 ? 0 : int.Parse(text.AsSpan(exponentAt + 1), CultureInfo.InvariantCulture);
        var decimalAt = mantissa.IndexOf('.');
        if (decimalAt >= 0)
        {
            exponent -= mantissa.Length - decimalAt - 1;
            mantissa = mantissa.Remove(decimalAt, 1);
        }
        return new(BigInteger.Parse(mantissa, CultureInfo.InvariantCulture), exponent);
    }

    private BigInteger At(int exponent) => Coefficient * BigInteger.Pow(10, Exponent - exponent);

    public int CompareTo(ReplayDecimal other)
    {
        var exponent = Math.Min(Exponent, other.Exponent);
        return At(exponent).CompareTo(other.At(exponent));
    }

    public static ReplayDecimal operator +(ReplayDecimal left, ReplayDecimal right)
    {
        var exponent = Math.Min(left.Exponent, right.Exponent);
        return RoundContext(left.At(exponent) + right.At(exponent), exponent);
    }

    public static ReplayDecimal operator -(ReplayDecimal left, ReplayDecimal right) =>
        left + new ReplayDecimal(-right.Coefficient, right.Exponent);

    public static ReplayDecimal operator *(ReplayDecimal left, ReplayDecimal right) => Multiply(left, right, Precision);

    internal static ReplayDecimal Multiply(ReplayDecimal left, ReplayDecimal right, int precision) =>
        RoundContext(left.Coefficient * right.Coefficient, left.Exponent + right.Exponent, precision);

    public static ReplayDecimal operator /(ReplayDecimal left, ReplayDecimal right) => Divide(left, right, Precision);

    internal static ReplayDecimal Divide(ReplayDecimal left, ReplayDecimal right, int precision)
    {
        var shift = precision + Digits(right.Coefficient) - Digits(left.Coefficient);
        var numerator = left.Coefficient * BigInteger.Pow(10, Math.Max(0, shift));
        var divisor = right.Coefficient * BigInteger.Pow(10, Math.Max(0, -shift));
        if (BigInteger.Abs(numerator / divisor) >= BigInteger.Pow(10, precision))
        {
            divisor *= 10;
            shift--;
        }
        return new(RoundedQuotient(numerator, divisor, MidpointRounding.ToEven), left.Exponent - right.Exponent - shift);
    }

    internal ReplayDecimal Quantize(int exponent, MidpointRounding mode) => exponent <= Exponent
        ? new(At(exponent), exponent)
        : new(RoundedQuotient(Coefficient, BigInteger.Pow(10, exponent - Exponent), mode), exponent);

    internal double ToDouble() => double.Parse(ToString(), CultureInfo.InvariantCulture);

    public override string ToString()
    {
        var digits = BigInteger.Abs(Coefficient).ToString(CultureInfo.InvariantCulture);
        if (Coefficient.IsZero)
        {
            return "0";
        }

        var magnitude = Exponent >= 0 ? digits + new string('0', Exponent)
            : digits.Length + Exponent > 0 ? digits.Insert(digits.Length + Exponent, ".")
            : "0." + new string('0', -Exponent - digits.Length) + digits;
        return Coefficient.Sign < 0 ? "-" + magnitude : magnitude;
    }

    private static ReplayDecimal RoundContext(BigInteger coefficient, int exponent, int precision = Precision)
    {
        var extra = Digits(coefficient) - precision;
        if (extra <= 0)
        {
            return new(coefficient, exponent);
        }

        var rounded = RoundedQuotient(coefficient, BigInteger.Pow(10, extra), MidpointRounding.ToEven);
        return new(rounded, exponent + extra);
    }

    private static int Digits(BigInteger integer) => BigInteger.Abs(integer).ToString(CultureInfo.InvariantCulture).Length;

    private static BigInteger RoundedQuotient(BigInteger numerator, BigInteger divisor, MidpointRounding mode)
    {
        var quotient = BigInteger.DivRem(numerator, divisor, out var remainder);
        var comparison = (BigInteger.Abs(remainder) * 2).CompareTo(BigInteger.Abs(divisor));
        var increase = mode != MidpointRounding.ToZero &&
            (comparison > 0 || comparison == 0 && (mode == MidpointRounding.AwayFromZero || !quotient.IsEven));
        return increase ? quotient + numerator.Sign * divisor.Sign : quotient;
    }
}
