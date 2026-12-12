using System.Collections.Concurrent;

namespace Simulator.Core;

public enum ClosedValueKind
{
    Constant,
    Candle,
    ExponentialMovingAverage,
    RelativeStrengthIndex,
    MoneyFlowIndex,
    MacdTrend,
    ParabolicSar,
    Research,
}

public enum CandleField
{
    Open,
    High,
    Low,
    Close,
    Volume,
    Turnover,
}

public sealed record ClosedIndicatorSpec(ClosedValueKind Kind, int IntervalMinutes = 0)
{
    public CandleField Field { get; init; } = CandleField.Close;
    public int Period { get; init; }
    public int Fast { get; init; }
    public int Slow { get; init; }
    public double Start { get; init; }
    public double Increment { get; init; }
    public double Maximum { get; init; }
    public double Constant { get; init; }
    public ResearchIndicator? ResearchModel { get; init; }

    public static ClosedIndicatorSpec ForResearch(string name, int intervalMinutes,
        IReadOnlyDictionary<string, object?>? parameters = null) =>
        new(ClosedValueKind.Research, intervalMinutes) { ResearchModel = ResearchIndicator.Create(name, parameters) };
}

public sealed class ClosedIndicatorSeries
{
    private readonly long[] closeTimes;

    internal ClosedIndicatorSeries(long[] closeTimes, double?[] values)
    {
        this.closeTimes = closeTimes;
        CloseTimes = Array.AsReadOnly(closeTimes);
        Values = Array.AsReadOnly(values);
    }

    public IReadOnlyList<long> CloseTimes { get; }
    public IReadOnlyList<double?> Values { get; }

    public double? ValueAt(long timeMs, int shift = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(shift);
        var index = IndexAt(timeMs, shift);
        return index >= 0 ? Values[index] : null;
    }

    internal int IndexAt(long timeMs, int shift)
    {
        var match = Array.BinarySearch(closeTimes, timeMs);
        return (match >= 0 ? match : ~match - 1) - shift;
    }
}

public sealed class ClosedSeries
{
    private const long MinuteMs = PreparedReplay.MinuteMs;
    private const int WeekMinutes = 7 * 24 * 60;
    private readonly HistoryBar[] rows;
    private readonly Dictionary<int, HistoryBar[]> warm;
    private readonly ConcurrentDictionary<int, IReadOnlyList<HistoryBar>> candles = new();
    private readonly ConcurrentDictionary<ClosedIndicatorSpec, ClosedIndicatorSeries> series = new();

    public ClosedSeries(IEnumerable<HistoryBar> minuteBars, IReadOnlyDictionary<int, HistoryBar[]>? warm = null)
        : this(minuteBars, warm, null) { }

    internal ClosedSeries(IEnumerable<HistoryBar> minuteBars, IReadOnlyDictionary<int, HistoryBar[]>? warm, SignalStageCache? cache)
    {
        rows = minuteBars.ToArray();
        this.warm = warm?.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray()) ?? [];
        SignalCache = cache;
    }

    internal SignalStageCache? SignalCache { get; }

    public static bool IsCandleStart(long startMs, int intervalMinutes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(intervalMinutes);
        // Unix epoch was Thursday. The first Monday was four days later.
        var width = intervalMinutes * MinuteMs;
        var remainder = startMs % width;
        var origin = intervalMinutes == WeekMinutes ? 4 * TimeSpan.MillisecondsPerDay : 0;
        return (remainder < 0 ? remainder + width : remainder) == origin;
    }

    internal static void ValidateWeeklyStart(long startMs, int intervalMinutes)
    {
        if (intervalMinutes == WeekMinutes && !IsCandleStart(startMs, intervalMinutes))
        {
            throw new InvalidDataException($"Weekly candle at {startMs} must start on Monday at 00:00 UTC.");
        }
    }

    public static HistoryBar[] Aggregate(IEnumerable<HistoryBar> rows, int intervalMinutes, int sourceMinutes = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceMinutes);
        if (intervalMinutes <= 0 || intervalMinutes % sourceMinutes != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(intervalMinutes), "Target interval must be a positive multiple of source interval.");
        }

        var width = intervalMinutes * MinuteMs;
        var sourceWidth = sourceMinutes * MinuteMs;
        var expectedCount = intervalMinutes / sourceMinutes;
        var result = new List<HistoryBar>();
        var bucket = new List<HistoryBar>();
        long bucketEnd = 0;
        long? previous = null;

        foreach (var row in rows)
        {
            var time = row.Prices.StartMs;
            ValidateWeeklyStart(time, sourceMinutes);
            if (previous is { } last && time <= last)
            {
                throw new InvalidDataException($"Rows must be strictly chronological at {time}.");
            }

            if (bucket.Count > 0 && time < bucketEnd)
            {
                if (time - previous == sourceWidth)
                {
                    bucket.Add(row);
                }
                else
                {
                    bucket.Clear();
                }
            }
            else
            {
                if (bucket.Count == expectedCount)
                {
                    result.Add(Summarize(bucket));
                }

                bucket.Clear();
                if (IsCandleStart(time, intervalMinutes))
                {
                    bucket.Add(row);
                    bucketEnd = time + width;
                }
            }

            previous = time;
        }

        if (bucket.Count == expectedCount)
        {
            result.Add(Summarize(bucket));
        }

        return result.ToArray();
    }

    public IReadOnlyList<HistoryBar> GetCandles(int intervalMinutes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(intervalMinutes);
        return candles.GetOrAdd(intervalMinutes, static (interval, source) => source.BuildCandles(interval), this);
    }

    public ClosedIndicatorSeries GetSeries(ClosedIndicatorSpec spec)
    {
        if (spec.Kind == ClosedValueKind.Constant)
        {
            throw new ArgumentException("Constant is available through ValueAt.", nameof(spec));
        }

        return series.GetOrAdd(spec, static (indicator, source) => source.BuildSeries(indicator), this);
    }

    public double? ValueAt(ClosedIndicatorSpec spec, long timeMs, int shift = 0)
    {
        if (spec.Kind == ClosedValueKind.Constant)
        {
            return spec.Constant;
        }

        ArgumentOutOfRangeException.ThrowIfNegative(shift);
        return GetSeries(spec).ValueAt(timeMs, shift);
    }

    private IReadOnlyList<HistoryBar> BuildCandles(int intervalMinutes)
    {
        var current = Aggregate(rows, intervalMinutes);
        if (current.Length == 0)
        {
            throw new InvalidDataException($"No complete candles at interval {intervalMinutes}.");
        }

        if (warm.TryGetValue(intervalMinutes, out var history) && history.Length > 0)
        {
            var lookup = current.ToDictionary(bar => bar.Prices.StartMs);
            var first = current[0].Prices.StartMs;
            var prefix = new List<HistoryBar>();
            foreach (var bar in history)
            {
                var time = bar.Prices.StartMs;
                ValidateWeeklyStart(time, intervalMinutes);
                if (lookup.TryGetValue(time, out var overlap) && bar != overlap)
                {
                    throw new InvalidDataException($"Warm-up overlaps a different OHLCV candle at {time}.");
                }

                if (time < first)
                {
                    prefix.Add(bar);
                }
            }

            current = [.. prefix, .. current];
        }

        var width = intervalMinutes * MinuteMs;
        for (var i = 1; i < current.Length; i++)
        {
            if (current[i].Prices.StartMs - current[i - 1].Prices.StartMs != width)
            {
                throw new InvalidDataException($"Gap in indicator warm-up at {current[i].Prices.StartMs}.");
            }
        }

        return Array.AsReadOnly(current);
    }

    private ClosedIndicatorSeries BuildSeries(ClosedIndicatorSpec spec)
    {
        if (spec.Kind is ClosedValueKind.ExponentialMovingAverage or ClosedValueKind.RelativeStrengthIndex
            or ClosedValueKind.MoneyFlowIndex or ClosedValueKind.MacdTrend)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(spec.Period);
        }

        if (spec.Kind == ClosedValueKind.MacdTrend)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(spec.Fast);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(spec.Slow);
        }

        var bars = GetCandles(spec.IntervalMinutes);
        double[] ClosePrices() => bars.Select(bar => bar.Prices.Close).ToArray();
        var values = spec.Kind switch
        {
            ClosedValueKind.Candle => bars.Select(bar => (double?)ReadField(bar, spec.Field)).ToArray(),
            ClosedValueKind.ExponentialMovingAverage => ClosedIndicators.Ema(ClosePrices(), spec.Period),
            ClosedValueKind.RelativeStrengthIndex => ClosedIndicators.Rsi(ClosePrices(), spec.Period),
            ClosedValueKind.MoneyFlowIndex => ClosedIndicators.Mfi(bars, spec.Period),
            ClosedValueKind.MacdTrend => ClosedIndicators.MacdTrend(ClosePrices(), spec.Fast, spec.Slow, spec.Period),
            ClosedValueKind.ParabolicSar => ClosedIndicators.ParabolicSar(bars, spec.Start, spec.Increment, spec.Maximum),
            ClosedValueKind.Research when spec.ResearchModel is { } research =>
                ResearchIndicators.Calculate(research, bars, spec.IntervalMinutes),
            _ => throw new ArgumentOutOfRangeException(nameof(spec), "Unknown closed indicator."),
        };
        var width = spec.IntervalMinutes * MinuteMs;
        return new(bars.Select(bar => bar.Prices.StartMs + width).ToArray(), values);
    }

    private static double ReadField(HistoryBar bar, CandleField field) => field switch
    {
        CandleField.Open => bar.Prices.Open,
        CandleField.High => bar.Prices.High,
        CandleField.Low => bar.Prices.Low,
        CandleField.Close => bar.Prices.Close,
        CandleField.Volume => bar.Volume,
        CandleField.Turnover => bar.Turnover,
        _ => throw new ArgumentOutOfRangeException(nameof(field)),
    };

    private static HistoryBar Summarize(List<HistoryBar> bucket)
    {
        var opening = bucket[0].Prices;
        var high = opening.High;
        var low = opening.Low;
        CompensatedSum volume = new(), turnover = new();
        foreach (var bar in bucket)
        {
            high = Math.Max(high, bar.Prices.High);
            low = Math.Min(low, bar.Prices.Low);
            volume.Add(bar.Volume);
            turnover.Add(bar.Turnover);
        }

        return new(new(opening.StartMs, opening.Open, high, low, bucket[^1].Prices.Close), volume.Value, turnover.Value);
    }
}
