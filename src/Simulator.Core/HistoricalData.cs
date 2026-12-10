namespace Simulator.Core;

public readonly record struct HistoryBar(Candle Prices, double Volume = 0, double Turnover = 0);

public sealed record FundingCoverage(string Status, int Observed, int? Expected = null,
    int? Missing = null, int? OffCadence = null);

public sealed record HistoryWindow(HistoryBar[] Trade, Candle[] Mark, Candle[] ExecutionTrade,
    Candle[] ExecutionMark, FundingCoverage Coverage);

public sealed class HistoricalData
{
    private const long Minute = PreparedReplay.MinuteMs;
    private readonly HistoryBar[] trade;
    private readonly Candle[] mark;
    private readonly int? fundingInterval;
    public InstrumentRules Instrument { get; }
    public IReadOnlyDictionary<long, double> Funding { get; }
    public IReadOnlyDictionary<int, HistoryBar[]> Warm { get; }

    public HistoricalData(IEnumerable<HistoryBar> trades, IEnumerable<Candle> marks,
        IEnumerable<KeyValuePair<long, double>> funding, int? fundingInterval, InstrumentRules instrument,
        IReadOnlyDictionary<int, HistoryBar[]> warm)
    {
        trade = Normalize(trades, 1, "Trade");
        mark = Normalize(marks.Select(c => new HistoryBar(c)), 1, "Mark").Select(b => b.Prices).ToArray();
        if (trade.Length != mark.Length || trade[0].Prices.StartMs != mark[0].StartMs)
            throw new InvalidDataException($"Trade/Mark timelines differ: {trade[0].Prices.StartMs} / {mark[0].StartMs}, counts {trade.Length} / {mark.Length}");

        var rates = new SortedDictionary<long, double>();
        foreach (var (time, rate) in funding)
        {
            if (!double.IsFinite(rate) || (rates.TryGetValue(time, out var previous) && previous != rate))
                throw new InvalidDataException($"Invalid or conflicting funding at {time}");
            rates[time] = rate;
        }
        Funding = rates;
        this.fundingInterval = fundingInterval;
        Instrument = instrument;
        Warm = warm;
    }

    private static HistoryBar[] Normalize(IEnumerable<HistoryBar> source, int interval, string name)
    {
        var unique = new Dictionary<long, HistoryBar>();
        foreach (var bar in source)
        {
            var c = bar.Prices;
            if (c.StartMs % Minute != 0 || !double.IsFinite(c.High) || !(0 < c.Low && c.Low <= c.Open
                && c.Open <= c.High && c.Low <= c.Close && c.Close <= c.High))
                throw new InvalidDataException($"{name}: invalid OHLC or timestamp at {c.StartMs}");
            if (!double.IsFinite(bar.Volume) || !double.IsFinite(bar.Turnover) || bar.Volume < 0 || bar.Turnover < 0)
                throw new InvalidDataException($"{name}: invalid volume or turnover at {c.StartMs}");
            if (!unique.TryAdd(c.StartMs, bar) && unique[c.StartMs] != bar)
                throw new InvalidDataException($"{name}: conflicting candle at {c.StartMs}");
        }
        if (unique.Count == 0)
            throw new InvalidDataException($"{name}: empty candle series");
        var bars = unique.Values.OrderBy(b => b.Prices.StartMs).ToArray();
        for (var i = 1; i < bars.Length; i++)
            if (bars[i].Prices.StartMs - bars[i - 1].Prices.StartMs != interval * Minute)
                throw new InvalidDataException($"{name}: gap before {bars[i].Prices.StartMs}");
        return bars;
    }

    // Neumaier compensation preserves small contributions as in Python 3.12 sum().
    private struct WarmSum
    {
        private double sum;
        private double correction;

        internal void Add(double value)
        {
            var next = sum + value;
            correction += sum >= value ? (sum - next) + value : (value - next) + sum;
            sum = next;
        }

        internal readonly double Value => sum + correction;
    }

    public static HistoryBar[] AggregateWarm(IEnumerable<HistoryBar> source, int sourceMinutes, int targetMinutes)
    {
        if (sourceMinutes <= 0 || targetMinutes <= 0 || targetMinutes % sourceMinutes != 0)
            throw new InvalidDataException($"Invalid warm interval {sourceMinutes} -> {targetMinutes}");
        var bars = Normalize(source, sourceMinutes, $"warm {targetMinutes}");
        int count = targetMinutes / sourceMinutes;
        var result = new List<HistoryBar>();
        for (var i = 0; i <= bars.Length - count; i++)
        {
            var first = bars[i].Prices;
            if (first.StartMs % (targetMinutes * Minute) != 0)
                continue;
            var high = first.High;
            var low = first.Low;
            WarmSum volume = default, turnover = default;
            for (var j = i; j < i + count; j++)
            {
                high = Math.Max(high, bars[j].Prices.High);
                low = Math.Min(low, bars[j].Prices.Low);
                volume.Add(bars[j].Volume);
                turnover.Add(bars[j].Turnover);
            }
            result.Add(new(new(first.StartMs, first.Open, high, low, bars[i + count - 1].Prices.Close), volume.Value, turnover.Value));
            i += count - 1;
        }
        return result.ToArray();
    }

    public HistoryWindow Window(long start, long end, long? minuteStart = null)
    {
        var origin = trade[0].Prices.StartMs;
        var first = minuteStart ?? origin;
        if (start >= end || start % Minute != 0 || end % Minute != 0)
            throw new InvalidDataException($"Invalid UTC window [{start}, {end})");
        if (first < origin || first >= start || first % Minute != 0 || end - Minute > trade[^1].Prices.StartMs)
            throw new InvalidDataException($"Insufficient history or invalid minute_start_ms {first} for [{start}, {end})");
        var skip = (int)((first - origin) / Minute);
        var offset = (int)((start - origin) / Minute);
        var length = (int)((end - start) / Minute);
        var execution = new Candle[length];
        for (var i = 0; i < length; i++)
            execution[i] = trade[offset + i].Prices;
        return new(trade[skip..], mark[skip..], execution, mark[offset..(offset + length)], Coverage(start, end));
    }

    private FundingCoverage Coverage(long start, long end)
    {
        var observed = Funding.Keys.Where(t => t >= start && t < end).ToArray();
        if (fundingInterval is not > 0)
            return new("UNVERIFIED", observed.Length);
        var cadence = fundingInterval.Value * Minute;
        long Ceiling(long time) => time / cadence + (time % cadence > 0 ? 1 : 0);
        var expected = checked((int)(Ceiling(end) - Ceiling(start)));
        var extra = observed.Count(t => t % cadence != 0);
        var missing = expected - (observed.Length - extra);
        return new(missing == 0 && extra == 0 ? "COMPLETE" : "INCOMPLETE", observed.Length, expected, missing, extra);
    }
}
