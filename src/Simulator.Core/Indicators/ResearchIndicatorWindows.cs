using Simulator.Core.History;
using Simulator.Core.Replay;

namespace Simulator.Core.Indicators;

internal static partial class ResearchIndicators
{
    private delegate double WindowValue(ReadOnlySpan<double?> window);

    private static double?[] Rolling(double?[] values, int period, WindowValue operation)
    {
        var result = new double?[values.Length];
        var consecutive = 0;
        for (var i = 0; i < values.Length; i++)
        {
            consecutive = values[i].HasValue ? consecutive + 1 : 0;
            if (consecutive >= period)
            {
                result[i] = operation(values.AsSpan(i - period + 1, period));
            }
        }
        return result;
    }

    private static double Sum(ReadOnlySpan<double?> window)
    {
        var sum = new CompensatedSum();
        foreach (var value in window)
        {
            sum.Add(value!.Value);
        }

        return sum.Value;
    }

    private static double Mean(ReadOnlySpan<double?> window) => Sum(window) / window.Length;

    private static double StandardDeviation(ReadOnlySpan<double?> window)
    {
        // Center before taking the mean so rounding near the price level does not flatten tiny moves.
        var origin = window[0]!.Value;
        var scale = 0.0;
        foreach (var value in window)
        {
            scale = Math.Max(scale, Math.Abs(value!.Value - origin));
        }

        if (scale == 0)
        {
            return 0;
        }

        var differences = new CompensatedSum();
        foreach (var value in window)
        {
            differences.Add((value!.Value - origin) / scale);
        }

        var mean = differences.Value / window.Length;
        var squared = new CompensatedSum();
        foreach (var value in window)
        {
            var centered = (value!.Value - origin) / scale - mean;
            squared.Add(centered * centered);
        }
        return scale * Math.Sqrt(squared.Value / window.Length);
    }

    private static double Median(ReadOnlySpan<double?> window)
    {
        var values = window.ToArray();
        Array.Sort(values);
        var middle = values.Length / 2;
        return values.Length % 2 == 0 ? (values[middle - 1]!.Value + values[middle]!.Value) / 2 : values[middle]!.Value;
    }

    private static double?[] Wilder(double?[] values, int period)
    {
        var result = new double?[values.Length];
        var seed = new CompensatedSum();
        var count = 0;
        var average = 0.0;
        for (var i = 0; i < values.Length; i++)
        {
            if (values[i] is not { } value)
            {
                continue;
            }

            if (count < period)
            {
                seed.Add(value);
                if (++count < period)
                {
                    continue;
                }

                average = seed.Value / period;
            }
            else
            {
                average += (value - average) / period;
            }

            result[i] = average;
        }
        return result;
    }

    private static double WeightedSum(ReadOnlySpan<double?> window, ReadOnlySpan<double> weights)
    {
        var sum = new CompensatedSum();
        for (var i = 0; i < window.Length; i++)
        {
            sum.Add(window[i]!.Value * weights[i]);
        }

        return sum.Value;
    }

    private static double?[] Wma(double?[] values, int period)
    {
        double Smooth(ReadOnlySpan<double?> window)
        {
            var sum = new CompensatedSum();
            for (var i = 0; i < window.Length; i++)
            {
                sum.Add((i + 1) * window[i]!.Value);
            }

            return sum.Value / (period * (period + 1.0) / 2);
        }

        return Rolling(values, period, Smooth);
    }

    private static double?[] Hull(double?[] values, int period)
    {
        var shortLine = Wma(values, Math.Max(1, period / 2));
        var longLine = Wma(values, period);
        return Wma(Combine(shortLine, longLine, static (a, b) => 2 * a - b), (int)Math.Sqrt(period));
    }

    private static double?[] Alma(double?[] values, int period, double offset, double sigma)
    {
        var center = offset * (period - 1);
        var width = period / sigma;
        double Weight(int index)
        {
            var distance = (index - center) / width;
            var square = distance * distance;
            if (double.IsFinite(distance) && double.IsPositiveInfinity(square))
            {
                throw new OverflowException("ALMA weight exponent exceeds the range of a double.");
            }

            return Math.Exp(-0.5 * square);
        }

        // The reference evaluates every weight even when there are too few candles.
        Weight(center <= (period - 1) / 2.0 ? period - 1 : 0);
        var nearest = (int)Math.Round(center);
        if (Weight(nearest) == 0)
        {
            throw new ArgumentException("ALMA weights underflow.");
        }

        if (period > values.Length)
        {
            return new double?[values.Length];
        }

        var weights = new double[period];
        var total = new CompensatedSum();
        for (var i = 0; i < weights.Length; i++)
        {
            weights[i] = Weight(i);
            total.Add(weights[i]);
        }
        return Rolling(values, period, window => WeightedSum(window, weights) / total.Value);
    }

    private static double?[] Lsma(double?[] values, int period, int offset)
    {
        if (period > values.Length)
        {
            return new double?[values.Length];
        }

        var center = (period - 1) / 2.0;
        var weights = new double[period];
        var variance = new CompensatedSum();
        for (var i = 0; i < weights.Length; i++)
        {
            var weight = i - center;
            weights[i] = weight;
            variance.Add(weight * weight);
        }

        return Rolling(values, period, window =>
            Mean(window) + WeightedSum(window, weights) / variance.Value * (center - offset));
    }

    private static double?[] Delay(double?[] values, int bars)
    {
        var result = new double?[values.Length];
        if (bars < values.Length)
        {
            Array.Copy(values, 0, result, bars, values.Length - bars);
        }

        return result;
    }

    private static double?[] Combine(double?[] a, double?[] b, Func<double?, double?, double?> combine)
    {
        var result = new double?[a.Length];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = combine(a[i], b[i]);
        }

        return result;
    }

    private static double?[] Volumes(IReadOnlyList<HistoryBar> bars) => bars.Select(bar => (double?)bar.Volume).ToArray();

    private static double?[] Typical(IReadOnlyList<HistoryBar> bars) => bars.Select(bar =>
        (double?)((bar.Prices.High + bar.Prices.Low + bar.Prices.Close) / 3)).ToArray();

    private static double?[] TrueRanges(IReadOnlyList<HistoryBar> bars, bool logarithmic = false)
    {
        var ranges = new double?[bars.Count];
        var previousClose = 0.0;
        for (var i = 0; i < bars.Count; i++)
        {
            var price = bars[i].Prices;
            var high = logarithmic ? Math.Log(price.High) : price.High;
            var low = logarithmic ? Math.Log(price.Low) : price.Low;
            ranges[i] = i == 0 ? high - low
                : Math.Max(high - low, Math.Max(Math.Abs(high - previousClose), Math.Abs(low - previousClose)));
            previousClose = logarithmic ? Math.Log(price.Close) : price.Close;
        }
        return ranges;
    }

    private static double?[] Atr(IReadOnlyList<HistoryBar> bars, int period, bool percentage)
    {
        var ranges = Wilder(TrueRanges(bars), period);
        if (percentage)
        {
            for (var i = 0; i < ranges.Length; i++)
            {
                ranges[i] = 100 * ranges[i] / bars[i].Prices.Close;
            }
        }
        return ranges;
    }

    private static double?[] SuperTrend(IReadOnlyList<HistoryBar> bars, int period, double k)
    {
        var spreads = Atr(bars, period, false);
        var result = new double?[bars.Count];
        double? upper = null;
        var lower = 0.0;
        var rising = false;
        for (var i = 0; i < bars.Count; i++)
        {
            if (spreads[i] is not { } spread)
            {
                continue;
            }

            var price = bars[i].Prices;
            var center = (price.High + price.Low) / 2;
            var baseUpper = center + k * spread;
            var baseLower = center - k * spread;
            if (upper is null)
            {
                (upper, lower) = (baseUpper, baseLower);
            }
            else
            {
                var previous = bars[i - 1].Prices.Close;
                if (baseUpper < upper || previous > upper)
                {
                    upper = baseUpper;
                }

                if (baseLower > lower || previous < lower)
                {
                    lower = baseLower;
                }

                rising = rising ? price.Close >= lower : price.Close > upper;
            }
            result[i] = rising ? lower : upper;
        }
        return result;
    }

    private static double BandValue(double lower, double center, double upper, Band band) => band switch
    {
        Band.Lower => lower,
        Band.Middle => center,
        Band.Upper => upper,
        Band.Width => 100 * (upper - lower) / center,
        _ => throw new ArgumentOutOfRangeException(nameof(band)),
    };

    private static double?[] Bollinger(double?[] close, int period, double k, Band band) =>
        Rolling(close, period, window =>
        {
            var center = Mean(window);
            var spread = k * StandardDeviation(window);
            return BandValue(center - spread, center, center + spread, band);
        });

    private static double?[] Donchian(IReadOnlyList<HistoryBar> bars, int period, Band band)
    {
        var result = new double?[bars.Count];
        for (var i = period - 1; i < bars.Count; i++)
        {
            var lower = double.PositiveInfinity;
            var upper = double.NegativeInfinity;
            for (var j = i - period + 1; j <= i; j++)
            {
                lower = Math.Min(lower, bars[j].Prices.Low);
                upper = Math.Max(upper, bars[j].Prices.High);
            }
            result[i] = BandValue(lower, (lower + upper) / 2, upper, band);
        }
        return result;
    }

    private static double?[] Keltner(Input source, int period, double k, double? atrPeriod, Band band)
    {
        var centers = ClosedIndicators.Ema(source.Close, period);
        if (band == Band.Middle)
        {
            return centers;
        }

        return Combine(centers, Atr(source.Bars, (int?)atrPeriod ?? period, false), (center, spread) =>
            center is { } c && spread is { } s ? BandValue(c - k * s, c, c + k * s, band) : null);
    }

    private static double?[] IchimokuSpanA(IReadOnlyList<HistoryBar> bars, int conversion, int basis) =>
        Delay(Combine(Donchian(bars, conversion, Band.Middle), Donchian(bars, basis, Band.Middle),
            static (a, b) => (a + b) / 2), 26);

    private static double[] SuperSmoother(double[] values, int period)
    {
        var angle = Math.Sqrt(2) * Math.PI / period;
        var decay = Math.Exp(-angle);
        var feedback1 = 2 * decay * Math.Cos(angle);
        var feedback2 = -(decay * decay);
        var weight = 1 - feedback1 - feedback2;
        var output = new double[values.Length];
        Array.Copy(values, output, Math.Min(values.Length, 2));
        for (var i = 2; i < values.Length; i++)
        {
            output[i] = weight * (values[i - 1] + values[i]) / 2 + feedback1 * output[i - 1] + feedback2 * output[i - 2];
        }

        return output;
    }

    private static double?[] MeanReversion(IReadOnlyList<HistoryBar> bars, int period, double k, Band band)
    {
        var centers = SuperSmoother(Typical(bars).Select(value => value!.Value).ToArray(), period);
        if (band == Band.Middle)
        {
            return centers.Select(value => (double?)value).ToArray();
        }

        var width = SuperSmoother(TrueRanges(bars).Select(value => value!.Value).ToArray(), period);
        var direction = band == Band.Lower ? -1 : 1;
        return centers.Select((value, i) => (double?)(value + direction * Math.PI * k * width[i])).ToArray();
    }

    private static double?[] Turtle(IReadOnlyList<HistoryBar> bars, int period, double innerAmplitude, Band band)
    {
        var result = new double?[bars.Count];
        if (period > bars.Count)
        {
            return result;
        }

        var centers = SuperSmoother(Typical(bars).Select(value => Math.Log(value!.Value)).ToArray(), period);
        var widths = SuperSmoother(TrueRanges(bars, true).Select(value => value!.Value).ToArray(), period);
        var direction = band == Band.Lower ? -1 : band == Band.Upper ? 1 : 0;
        for (var i = period - 1; i < bars.Count; i++)
        {
            var exponent = centers[i] + direction * innerAmplitude * widths[i];
            var value = Math.Exp(exponent);
            if (double.IsFinite(exponent) && double.IsPositiveInfinity(value))
            {
                throw new OverflowException("Turtle Zone exponential exceeds the range of a double.");
            }

            result[i] = value;
        }
        return result;
    }
}
