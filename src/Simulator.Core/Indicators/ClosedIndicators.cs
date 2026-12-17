using System.Globalization;
using System.Numerics;
using Simulator.Core.History;
using Simulator.Core.Replay;

namespace Simulator.Core.Indicators;

internal static class ClosedIndicators
{
    internal static double?[] Ema(ReadOnlySpan<double> prices, int period)
    {
        var result = new double?[prices.Length];
        if (prices.Length < period)
        {
            return result;
        }

        var average = Sum(prices[..period]) / period;
        var alpha = 2.0 / (period + 1.0);
        result[period - 1] = average;
        for (var i = period; i < prices.Length; i++)
        {
            average += alpha * (prices[i] - average);
            result[i] = average;
        }
        return result;
    }

    internal static double?[] Rsi(ReadOnlySpan<double> prices, int period)
    {
        var result = new double?[prices.Length];
        if (prices.Length <= period)
        {
            return result;
        }

        CompensatedSum gains = new(), losses = new();
        for (var i = 1; i <= period; i++)
        {
            var change = prices[i] - prices[i - 1];
            gains.Add(Math.Max(change, 0));
            losses.Add(Math.Max(-change, 0));
        }

        var gain = gains.Value / period;
        var loss = losses.Value / period;
        for (var i = period; i < prices.Length; i++)
        {
            if (i > period)
            {
                var change = prices[i] - prices[i - 1];
                gain += (Math.Max(change, 0) - gain) / period;
                loss += (Math.Max(-change, 0) - loss) / period;
            }
            var total = gain + loss;
            result[i] = total == 0 ? 50 : 100 * gain / total;
        }
        return result;
    }

    internal static double?[] Mfi(IReadOnlyList<HistoryBar> bars, int period)
    {
        var result = new double?[bars.Count];
        if (bars.Count < period)
        {
            return result;
        }

        var direction = TypicalPriceDirections(bars);
        var positive = new double[bars.Count];
        var negative = new double[bars.Count];
        for (var i = 1; i < bars.Count; i++)
        {
            var bar = bars[i];
            var price = bar.Prices;
            var flow = (price.High + price.Low + price.Close) / 3 * bar.Volume;
            if (direction[i] > 0)
            {
                positive[i] = flow;
            }
            else if (direction[i] < 0)
            {
                negative[i] = flow;
            }
        }

        for (var i = period - 1; i < bars.Count; i++)
        {
            var start = i - period + 1;
            var up = Sum(positive.AsSpan(start, period));
            var down = Sum(negative.AsSpan(start, period));
            var total = up + down;
            result[i] = total == 0 ? 50 : 100 * up / total;
        }
        return result;
    }

    internal static double?[] MacdTrend(ReadOnlySpan<double> prices, int fast, int slow, int signal)
    {
        var result = new double?[prices.Length];
        var first = Math.Max(fast, slow) - 1;
        if (first >= prices.Length || signal > prices.Length - first)
        {
            return result;
        }

        var fastLine = Ema(prices, fast);
        var slowLine = Ema(prices, slow);
        var line = new double[prices.Length - first];
        for (var i = first; i < prices.Length; i++)
        {
            line[i - first] = fastLine[i]!.Value - slowLine[i]!.Value;
        }

        var signalLine = Ema(line, signal);
        for (var i = signal - 1; i < line.Length; i++)
        {
            result[first + i] = line[i] - signalLine[i]!.Value;
        }

        return result;
    }

    internal static double?[] ParabolicSar(IReadOnlyList<HistoryBar> bars, double start, double increment, double maximum)
    {
        var result = new double?[bars.Count];
        if (bars.Count < 2)
        {
            return result;
        }

        var up = bars[1].Prices.Close > bars[0].Prices.Close;
        var value = up ? bars[0].Prices.Low : bars[0].Prices.High;
        var extreme = up ? bars[1].Prices.High : bars[1].Prices.Low;
        var acceleration = start;
        for (var i = 1; i < bars.Count; i++)
        {
            var candle = bars[i].Prices;
            var first = i == 1;
            value += acceleration * (extreme - value);
            if (up && value > candle.Low)
            {
                (up, value, extreme, acceleration) = (false, extreme, candle.Low, start);
                first = true;
            }
            else if (!up && value < candle.High)
            {
                (up, value, extreme, acceleration) = (true, extreme, candle.High, start);
                first = true;
            }

            if (!first)
            {
                if (up && candle.High > extreme)
                {
                    (extreme, acceleration) = (candle.High, Math.Min(maximum, acceleration + increment));
                }
                else if (!up && candle.Low < extreme)
                {
                    (extreme, acceleration) = (candle.Low, Math.Min(maximum, acceleration + increment));
                }
            }

            var previous = bars[i - 1].Prices;
            var earlier = bars[Math.Max(0, i - 2)].Prices;
            value = up ? Math.Min(Math.Min(value, previous.Low), earlier.Low)
                : Math.Max(Math.Max(value, previous.High), earlier.High);
            result[i] = value;
        }
        return result;
    }

    private static double Sum(ReadOnlySpan<double> values)
    {
        var sum = new CompensatedSum();
        foreach (var value in values)
        {
            sum.Add(value);
        }

        return sum.Value;
    }

    private static int[] TypicalPriceDirections(IReadOnlyList<HistoryBar> bars)
    {
        var result = new int[bars.Count];
        // At most 22 fractional and 6 integer digits in H + L + C for these prices.
        if (bars.All(bar => bar.Prices is { Low: >= 1e-6, High: < 1e5 }))
        {
            var previous = DecimalHlc(bars[0].Prices);
            for (var i = 1; i < bars.Count; i++)
            {
                var total = DecimalHlc(bars[i].Prices);
                result[i] = total.CompareTo(previous);
                previous = total;
            }
        }
        else
        {
            var previous = DecimalContextHlc(bars[0].Prices);
            for (var i = 1; i < bars.Count; i++)
            {
                var total = DecimalContextHlc(bars[i].Prices);
                result[i] = total.CompareTo(previous);
                previous = total;
            }
        }
        return result;
    }

    private static decimal DecimalHlc(Candle candle)
    {
        static decimal Price(double value) => decimal.Parse(value.ToString("R", CultureInfo.InvariantCulture),
            NumberStyles.Float, CultureInfo.InvariantCulture);
        return Price(candle.High) + Price(candle.Low) + Price(candle.Close);
    }

    private static DecimalContextNumber DecimalContextHlc(Candle candle) =>
        DecimalContextNumber.FromDouble(candle.High)
            .Add(DecimalContextNumber.FromDouble(candle.Low))
            .Add(DecimalContextNumber.FromDouble(candle.Close));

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
