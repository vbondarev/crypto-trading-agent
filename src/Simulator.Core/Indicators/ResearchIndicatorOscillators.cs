using Simulator.Core.History;
using Simulator.Core.Replay;

namespace Simulator.Core.Indicators;

internal static partial class ResearchIndicators
{
    private static double?[] Macd(double[] close, int fast, int slow) =>
        Combine(ClosedIndicators.Ema(close, fast), ClosedIndicators.Ema(close, slow), static (a, b) => a - b);

    private static double?[] MacdSignal(double[] close, int fast, int slow, int period)
    {
        var result = new double?[close.Length];
        var first = Math.Max(fast, slow) - 1;
        if (first >= close.Length || period > close.Length - first)
        {
            return result;
        }

        var line = Macd(close, fast, slow).AsSpan(first).ToArray();
        var values = ClosedIndicators.Ema(Array.ConvertAll(line, value => value!.Value), period);
        Array.Copy(values, 0, result, first, values.Length);
        return result;
    }

    private static double Minimum(ReadOnlySpan<double?> window)
    {
        var value = window[0]!.Value;
        foreach (var item in window[1..])
        {
            value = Math.Min(value, item!.Value);
        }

        return value;
    }

    private static double Maximum(ReadOnlySpan<double?> window)
    {
        var value = window[0]!.Value;
        foreach (var item in window[1..])
        {
            value = Math.Max(value, item!.Value);
        }

        return value;
    }

    private static double?[] OscillatorRange(double?[] values, double?[] lows, double?[] highs, int period)
    {
        var lower = Rolling(lows, period, Minimum);
        var upper = Rolling(highs, period, Maximum);
        var result = new double?[values.Length];
        for (var i = 0; i < result.Length; i++)
        {
            if (lower[i] is { } low && upper[i] is { } high)
            {
                result[i] = high > low ? 100 * (values[i] - low) / (high - low) : 50;
            }
        }
        return result;
    }

    private static double?[] CandleOscillatorRange(IReadOnlyList<HistoryBar> bars, double?[] close, int period) =>
        OscillatorRange(close, bars.Select(bar => (double?)bar.Prices.Low).ToArray(),
            bars.Select(bar => (double?)bar.Prices.High).ToArray(), period);

    private static double?[] Stochastic(IReadOnlyList<HistoryBar> bars, double?[] close, int period, int smoothK, int? smoothD) =>
        SmoothStochastic(CandleOscillatorRange(bars, close, period), smoothK, smoothD);

    private static double?[] StochasticRsi(double[] close, int rsiPeriod, int stochPeriod, int smoothK, int? smoothD)
    {
        var values = ClosedIndicators.Rsi(close, rsiPeriod);
        return SmoothStochastic(OscillatorRange(values, values, values, stochPeriod), smoothK, smoothD);
    }

    private static double?[] SmoothStochastic(double?[] raw, int smoothK, int? smoothD)
    {
        var line = Rolling(raw, smoothK, Mean);
        return smoothD is { } period ? Rolling(line, period, Mean) : line;
    }

    private static double?[] Williams(IReadOnlyList<HistoryBar> bars, double?[] close, int period) =>
        CandleOscillatorRange(bars, close, period).Select(value => value - 100).ToArray();

    private static double?[] Cci(IReadOnlyList<HistoryBar> bars, int period) =>
        Rolling(Typical(bars), period, window =>
        {
            var mean = Mean(window);
            var total = new CompensatedSum();
            foreach (var value in window)
            {
                total.Add(Math.Abs(value!.Value - mean));
            }

            var deviation = total.Value / window.Length;
            return deviation == 0 ? 0 : (window[^1]!.Value - mean) / (0.015 * deviation);
        });

    private static double?[] Cmo(double[] close, int period)
    {
        var changes = new double?[close.Length];
        for (var i = 1; i < close.Length; i++)
        {
            changes[i] = close[i] - close[i - 1];
        }

        return Rolling(changes, period, window =>
        {
            var absolute = new CompensatedSum();
            foreach (var value in window)
            {
                absolute.Add(Math.Abs(value!.Value));
            }

            return absolute.Value == 0 ? 0 : 100 * Sum(window) / absolute.Value;
        });
    }

    private static double?[] Awesome(IReadOnlyList<HistoryBar> bars)
    {
        var midpoints = bars.Select(bar => (double?)((bar.Prices.High + bar.Prices.Low) / 2)).ToArray();
        return Combine(Rolling(midpoints, 5, Mean), Rolling(midpoints, 34, Mean), static (a, b) => a - b);
    }

    private static double?[] Adx(IReadOnlyList<HistoryBar> bars, int period, int smoothing)
    {
        var positive = new double?[bars.Count];
        var negative = new double?[bars.Count];
        for (var i = 1; i < bars.Count; i++)
        {
            var previous = bars[i - 1].Prices;
            var current = bars[i].Prices;
            var up = current.High - previous.High;
            var down = previous.Low - current.Low;
            positive[i] = up > down && up > 0 ? up : 0;
            negative[i] = down > up && down > 0 ? down : 0;
        }
        var indices = Combine(Wilder(positive, period), Wilder(negative, period), static (a, b) =>
            a is null ? null : a + b == 0 ? 0 : 100 * Math.Abs(a.Value - b!.Value) / (a + b));
        return Wilder(indices, smoothing);
    }

    private static double?[] Vortex(IReadOnlyList<HistoryBar> bars, int period, bool positive)
    {
        var moves = new double?[bars.Count];
        for (var i = 1; i < bars.Count; i++)
        {
            var previous = bars[i - 1].Prices;
            var current = bars[i].Prices;
            moves[i] = positive ? Math.Abs(current.High - previous.Low) : Math.Abs(current.Low - previous.High);
        }
        var ranges = TrueRanges(bars);
        ranges[0] = null;
        return Combine(Rolling(moves, period, Sum), Rolling(ranges, period, Sum),
            static (numerator, denominator) => numerator is null ? null : denominator == 0 ? 0 : numerator / denominator);
    }

    private static double?[] Vwma(IReadOnlyList<HistoryBar> bars, double[] close, int period)
    {
        var volume = Volumes(bars);
        var turnover = Rolling(volume.Select((value, i) => value * close[i]).ToArray(), period, Sum);
        var total = Rolling(volume, period, Sum);
        for (var i = 0; i < turnover.Length; i++)
        {
            if (turnover[i].HasValue)
            {
                turnover[i] = total[i] == 0 ? close[i] : turnover[i] / total[i];
            }
        }

        return turnover;
    }

    private static double?[] Chaikin(IReadOnlyList<HistoryBar> bars, int fast, int slow)
    {
        var accumulated = 0.0;
        var line = new double[bars.Count];
        for (var i = 0; i < bars.Count; i++)
        {
            var bar = bars[i];
            var price = bar.Prices;
            if (price.High > price.Low)
            {
                accumulated += (2 * price.Close - price.High - price.Low) / (price.High - price.Low) * bar.Volume;
            }

            line[i] = accumulated;
        }
        return Macd(line, fast, slow);
    }

    private static double?[] VolumeRatio(IReadOnlyList<HistoryBar> bars, int period, bool previous, bool median)
    {
        var volume = Volumes(bars);
        var baseline = Rolling(volume, period, median ? Median : Mean);
        if (previous)
        {
            baseline = Delay(baseline, 1);
        }

        return Combine(volume, baseline, static (value, basis) => basis is null or 0 ? null : value / basis);
    }

    private static double?[] RateOfChange(double[] close, int period)
    {
        var result = new double?[close.Length];
        for (var i = period; i < close.Length; i++)
        {
            result[i] = 100 * (close[i] / close[i - period] - 1);
        }

        return result;
    }

    private static double?[] ConnorsRsi(double[] close, int rsiLength, int upDownLength, int rocLength)
    {
        if (close.Length - 1 <= rocLength)
        {
            return new double?[close.Length];
        }

        var streaks = new double[close.Length];
        var returns = new double?[close.Length];
        for (var i = 1; i < close.Length; i++)
        {
            var current = close[i];
            var previous = close[i - 1];
            var last = streaks[i - 1];
            streaks[i] = current > previous ? Math.Max(last, 0) + 1
                : current < previous ? Math.Min(last, 0) - 1 : 0;
            returns[i] = current / previous - 1;
        }
        var ranks = Rolling(returns, rocLength + 1, window =>
        {
            var rank = 0;
            foreach (var value in window[..^1])
            {
                if (value < window[^1])
                {
                    rank++;
                }
            }

            return 100.0 * rank / rocLength;
        });
        var priceRsi = ClosedIndicators.Rsi(close, rsiLength);
        var streakRsi = ClosedIndicators.Rsi(streaks, upDownLength);
        for (var i = 0; i < ranks.Length; i++)
        {
            ranks[i] = (priceRsi[i] + streakRsi[i] + ranks[i]) / 3;
        }

        return ranks;
    }

    private static double?[] RelativeVolatility(double[] close, double?[] values, int period)
    {
        var deviation = Rolling(values, period, StandardDeviation);
        var first = Math.Min(close.Length, Math.Max(1, period - 1));
        var up = new double[close.Length - first];
        var down = new double[up.Length];
        for (var i = first; i < close.Length; i++)
        {
            if (close[i] > close[i - 1])
            {
                up[i - first] = deviation[i]!.Value;
            }
            else
            {
                down[i - first] = deviation[i]!.Value;
            }
        }
        var output = Combine(ClosedIndicators.Ema(up, 14), ClosedIndicators.Ema(down, 14),
            static (a, b) => a + b == 0 ? null : 100 * a / (a + b));
        var result = new double?[close.Length];
        output.CopyTo(result, first);
        return result;
    }
}
