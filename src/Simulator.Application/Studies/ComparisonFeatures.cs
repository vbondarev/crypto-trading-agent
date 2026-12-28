using static Simulator.Application.Studies.PriceStructure;

namespace Simulator.Application.Studies;

internal static class ComparisonFeatures
{
    internal sealed record Values(decimal? Volume, decimal? Fast, decimal? Slow, decimal? FastSlope,
        decimal? SlowSlope, decimal? Rsi, int? RsiSign, decimal? Relative, decimal? Change, int? Regime,
        int? PriceSign, decimal? PriorRsiChange)
    {
        public decimal? Spread => Slow - Fast;
        public decimal? SpreadChange => FastSlope - SlowSlope;
        public int? Order => Sign(Spread);
    }

    internal static int? Sign(decimal? value) => value.HasValue ? Math.Sign(value.Value) : null;

    internal static decimal? Ratio(decimal? numerator, decimal? denominator) =>
        denominator > 0 ? numerator / denominator : null;

    internal static (decimal Low, decimal High) Bounds(decimal[] sorted) =>
        (sorted[(sorted.Length - 1) / 3], sorted[2 * (sorted.Length - 1) / 3]);

    internal static int? Band(decimal value, (decimal Low, decimal High) limits) =>
        limits.High == limits.Low ? null : value < limits.Low ? -1 : value > limits.High ? 1 : 0;

    internal static Values[] Indicators(IReadOnlyList<Bar> bars, int lookback, CancellationToken token)
    {
        var result = new Values[bars.Count];
        var first = 0;
        decimal total = 0, gains = 0, losses = 0, ranges = 0;
        decimal? fast = null, slow = null, atr = null;
        var history = new Queue<decimal>();
        for (var i = 0; i < bars.Count; ++i)
        {
            token.ThrowIfCancellationRequested();
            var b = bars[i];
            if (i == 0 || bars[i - 1].Closed != b.Time)
            {
                first = i;
                fast = slow = atr = null;
                total = gains = losses = ranges = 0;
                history.Clear();
            }
            var count = i - first + 1;
            var prior = count > 1 ? result[i - 1] : null;
            var close = b.Close;
            var last = count > 1 ? bars[i - 1].Close : close;
            total += close;
            decimal? Average(decimal? value, int period) => count == period ? total / period :
                value + 2 * (close - value) / (period + 1);
            var oldFast = fast;
            var oldSlow = slow;
            fast = Average(fast, 20);
            slow = Average(slow, 50);
            var change = close - last;
            var gain = Math.Max(0, change);
            var loss = Math.Max(0, -change);
            gains = count <= 15 ? gains + gain : gains * 13 / 14 + gain;
            losses = count <= 15 ? losses + loss : losses * 13 / 14 + loss;
            decimal? rsi = count < 15 ? null : gains + losses == 0 ? 50 : 100 * gains / (gains + losses);
            var range = Math.Max(last, b.High) - Math.Min(last, b.Low);
            ranges += range;
            atr = count == 14 ? ranges / 14 : atr + (range - atr) / 14;
            decimal? Percent(decimal? x) => Ratio(x * 100, close);
            var relative = Percent(atr);
            int? regime = null;
            if (relative.HasValue)
            {
                if (history.Count == lookback)
                {
                    regime = Band(relative.Value, Bounds(history.Order().ToArray()));
                    history.Dequeue();
                }
                history.Enqueue(relative.Value);
            }
            else
            {
                history.Clear();
            }
            decimal? volume = null;
            if (count > 20)
            {
                var previous = Enumerable.Range(i - 20, 20).Select(j => bars[j].Volume).Order().ToArray();
                if (previous[0] != null)
                {
                    volume = Ratio(b.Volume, (previous[9] + previous[10]) / 2);
                }
            }
            result[i] = new(volume, Percent(close - fast), Percent(close - slow), Percent(fast - oldFast),
                Percent(slow - oldSlow), rsi, Sign(rsi - prior?.Rsi), relative, relative - prior?.Relative, regime,
                count == 1 ? null : Math.Sign(change), count > 2 ? prior?.Rsi - result[i - 2].Rsi : null);
        }
        return result;
    }

    internal static Dictionary<long, (long Known, int State)> Market(IEnumerable<Bar> bars, int length)
    {
        var history = new Queue<decimal>();
        var result = new Dictionary<long, (long, int)>();
        Bar? previous = null;
        foreach (var b in bars)
        {
            if (previous == null || b.Time != previous.Closed || previous.Close <= 0)
            {
                history.Clear();
            }
            else
            {
                var change = b.Close / previous.Close - 1;
                if (history.Count == length)
                {
                    var threshold = Bounds(history.Order().ToArray()).Low;
                    result[b.Time] = (b.Known, Math.Abs(change) <= threshold ? 0 : Math.Sign(change));
                    history.Dequeue();
                }
                history.Enqueue(Math.Abs(change));
            }
            previous = b;
        }
        return result;
    }

    internal sealed record Alternative(int Width, int Delay, int Peaks, int DifferentExtremes,
        int Changes, int Conflicts, int Available, int OwnStarts = 0, int DifferentStarts = 0);

    internal static readonly decimal[] Factors = [0.5m, 1, 1.5m, 2];
    internal static readonly int[] Widths = [3, 5, 7];

    internal static int? Code(Trend trend) => trend.High is int h && trend.Low is int l ? 3 * h + l : null;

    internal static int?[][] Trends(IReadOnlyList<Bar> bars, int width, Scale scale, out Alternative summary,
        CancellationToken token)
    {
        var swings = Factors.Select(m => new Swing("atr", m)).Prepend(new Swing("basic", null)).ToArray();
        var values = new int?[bars.Count][];
        var start = 0;
        var changes = 0;
        var conflicts = 0;
        var available = 0;
        var peaks = new HashSet<(long, bool)>();
        var first = bars.Count - scale.Samples.Length;
        for (var i = 0; i < bars.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (i > 0 && bars[i - 1].Closed != bars[i].Time)
            {
                start = i;
                foreach (var swing in swings)
                {
                    swing.Reset(bars[i - 1].Closed);
                }
            }
            if (i - start >= width - 1)
            {
                var k = i - width / 2;
                var middle = bars[k];
                var top = true;
                var bottom = true;
                for (var j = i - width + 1; j <= i; j++)
                {
                    if (k == j)
                    {
                        continue;
                    }

                    top &= middle.High > bars[j].High;
                    bottom &= middle.Low < bars[j].Low;
                }
                if (i >= first && top)
                {
                    peaks.Add((middle.Time, true));
                }

                if (i >= first && bottom)
                {
                    peaks.Add((middle.Time, false));
                }

                if (top != bottom)
                {
                    var point = new Pivot(middle.Time, bars[i].Known, top ? middle.High : middle.Low, top, middle.Atr);
                    foreach (var swing in swings)
                    {
                        swing.Accept(point);
                    }
                }
            }
            var row = swings.Select(x => Code(x.Direction())).ToArray();
            values[i] = row;
            if (i >= first && row[0] != null)
            {
                available++;
                if (i > start && values[i - 1][0] is int old && old != row[0])
                {
                    changes++;
                }

                if (Code(scale.Samples[i - first].Basic) is int reference && reference != row[0])
                {
                    conflicts++;
                }
            }
        }
        var count = peaks.Count;
        peaks.SymmetricExceptWith(scale.Points.Select(p => (p.Time, p.Top)));
        summary = new(width, width / 2, count, peaks.Count, changes, conflicts, available);
        return values;
    }
}
