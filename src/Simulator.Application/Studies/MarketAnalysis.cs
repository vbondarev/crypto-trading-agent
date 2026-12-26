using Simulator.Application.Storage.CandleHistory;
using Simulator.Application.Storage.Repositories;

namespace Simulator.Application.Studies;

using Research = Simulator.Contracts.Studies.Research;

internal static class MarketAnalysis
{
    internal const long Hour = MarketInput.Hour;
    private const int Window = 168;
    internal sealed record Point(long Time, decimal Percent);
    internal sealed record Series(string Symbol, Point[] Points, decimal? Week, decimal? Month, string SourceHash,
        bool Gaps, long? First, long? Last);
    internal sealed record Comparison(string Symbol, decimal Observed, decimal Independent);
    internal sealed record Sample(long Time, Point[] Points);
    internal sealed record Outcome(int Up, int Down, int Flat, int Unknown, long[] Times, Sample[] Examples,
        string? Limit, string? Hypothesis);
    internal sealed record Cell(string Key, string Btc, string Eth, int Count, decimal? Share,
        decimal? Median, decimal? Q1, decimal? Q3, Outcome Analogs, string? Explanation = null);
    internal sealed record Horizon(int Hours, int Observations, Cell[] Cells, Comparison[] Matches, int Sensitive);
    internal sealed record Report(string Run, string Version, string Method, string Instructions, Conditions Conditions,
        Series[] Chart, Horizon[] Horizons, string Protocol, string Source);

    private sealed record Feature(decimal Return, int Direction, decimal ReturnRank, decimal AtrRank, bool Known, bool Sensitive);
    private sealed record Reading(long Time, Feature[] Values, int Pair);
    private static readonly string[] Names = ["Рост", "Боковик", "Снижение"];

    internal static decimal Percent(decimal fraction) => Math.Round(fraction * 100, 2, MidpointRounding.AwayFromZero);

    internal static decimal Quantile(decimal[] sorted, decimal p)
    {
        var index = (sorted.Length - 1) * p;
        var left = (int)index;
        return sorted[left] + (index - left) * (sorted[(int)Math.Ceiling(index)] - sorted[left]);
    }

    private static Series Chart(MarketInput input, Conditions conditions)
    {
        var first = input.Graph[0].Close!.Value;
        var start = conditions.Start.ToUnixTimeMilliseconds();
        decimal? Change(DateTimeOffset from)
        {
            if (start % Hour != 0)
            {
                var left = from.ToUnixTimeMilliseconds();
                var innerStart = left - left % Hour + Hour;
                var innerEnd = start - start % Hour;
                var window = input.Boundaries.Where(m => m.Closed >= left && m.Closed <= innerStart)
                    .Concat(input.Hours.Where(m => m.Opened >= innerStart && m.Closed <= innerEnd))
                    .Concat(input.Boundaries.Where(m => m.Opened >= innerEnd && m.Closed <= start));
                var expected = left - 60000;
                decimal? baseline = null, last = null;
                foreach (var bar in window)
                {
                    if (bar.Opened != expected)
                    {
                        return null;
                    }
                    baseline ??= bar.Close;
                    last = bar.Close;
                    expected = bar.Closed;
                }
                return expected == start ? Percent(last!.Value / baseline!.Value - 1) : null;
            }
            var bars = input.Hours.Where(x => x.Closed >= from.ToUnixTimeMilliseconds() && x.Closed <= start).ToArray();
            if (bars.Length == 0 || bars[0].Closed != from.ToUnixTimeMilliseconds() || bars[^1].Closed != start ||
                (bars.Length - 1) * Hour != start - bars[0].Closed)
            {
                return null;
            }
            return Percent(bars[^1].Close!.Value / bars[0].Close!.Value - 1);
        }

        return new(input.Symbol, input.Graph.Select(m => new Point(m.Closed, Percent(m.Close!.Value / first - 1))).ToArray(),
            Change(conditions.Start.AddDays(-7)), Change(conditions.Start.AddMonths(-1)), input.Digest,
            input.Incomplete, input.Hours.FirstOrDefault()?.Opened, input.Hours.LastOrDefault()?.Closed);
    }

    internal static Report Calculate(Research run, MarketInput[] input, CancellationToken token)
    {
        if (!run.Instruments().SequenceEqual(input.Select(i => i.Symbol)) ||
            input.Any(i => !input[0].Graph.Select(p => p.Closed).SequenceEqual(i.Graph.Select(p => p.Closed))))
        {
            throw new InvalidDataException();
        }
        var chart = input.Select(i => Chart(i, run.Conditions)).ToArray();
        var horizons = new[] { 1, 4, 24 }.Select(h => CalculateHorizon(input, run.Conditions, h, token)).ToArray();
        return new(run.Id, run.DataVersion!, run.MethodologyVersion, run.InstructionVersion, run.Conditions,
            chart, horizons, "market-v1 · H1 · 168 · q 1/3 (1/4, 0.40) · ATR14 · d≤0.10 · n≥5 · 60%",
            "Bybit linear USDT · сделки M1, ранняя история H1");
    }

    private static Dictionary<long, Feature> Features(Minute[] bars, int h, CancellationToken token)
    {
        var result = new Dictionary<long, Feature>();
        var returns = new decimal[bars.Length];
        var atr = new decimal[bars.Length];
        var tr = new decimal[bars.Length];
        var ordered = new decimal[Window];
        var begin = 0;
        var warmup = Window + Math.Max(14, h);
        for (var i = 0; i < bars.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var m = bars[i];
            if (i == 0 || bars[i - 1].Closed != m.Opened)
            {
                begin = i;
                continue;
            }

            var close = m.Close!.Value;
            var prior = bars[i - 1].Close!.Value;
            tr[i] = Math.Max(m.High!.Value, prior) - Math.Min(m.Low!.Value, prior);
            if (i - begin >= h)
            {
                returns[i] = close / bars[i - h].Close!.Value - 1;
            }
            if (i - begin >= 14)
            {
                decimal range = 0;
                for (var j = 0; j < 14; j++)
                {
                    range += tr[i - j];
                }
                atr[i] = range / 14 / close;
            }
            if (i - begin < warmup)
            {
                continue;
            }

            // The first millisecond after close is the exclusive information cutoff.
            var known = true;
            decimal rank = 0, volatility = 0;
            for (var j = i - warmup; j <= i; j++)
            {
                known &= bars[j].Available <= m.Closed;
                if (j < i - Window || j == i)
                {
                    continue;
                }
                ordered[i - j - 1] = Math.Abs(returns[j]);
                rank += returns[j] < returns[i] ? 1 : returns[j] == returns[i] ? 0.5m : 0;
                volatility += atr[j] < atr[i] ? 1 : atr[j] == atr[i] ? 0.5m : 0;
            }
            Array.Sort(ordered);
            int Classify(decimal q) => Math.Abs(returns[i]) <= Quantile(ordered, q) ? 1 : returns[i] > 0 ? 0 : 2;
            result.Add(m.Closed, new(returns[i], Classify(1m / 3), rank / Window, volatility / Window,
                known, Classify(0.25m) != Classify(0.40m)));
        }
        return result;
    }

    private static Horizon CalculateHorizon(MarketInput[] input, Conditions conditions, int h, CancellationToken token)
    {
        var start = conditions.Start.ToUnixTimeMilliseconds();
        var end = conditions.End.ToUnixTimeMilliseconds();
        var columns = input.Select(i => Features(i.Hours, h, token)).ToArray();
        int Index(string symbol) => Array.FindIndex(input, x => x.Symbol == symbol);
        var btc = Index("BTCUSDT");
        var eth = Index("ETHUSDT");
        var window = h * Hour;
        var prices = input[0].Hours.ToDictionary(x => x.Closed, x => x.Close!.Value);
        var rows = new List<Reading>();
        var prior = new List<Reading>();
        foreach (var t in columns[0].Keys.Order())
        {
            if (t > end || columns.Any(c => !c.ContainsKey(t)))
            {
                continue;
            }
            var values = columns.Select(c => c[t]).ToArray();
            var reading = new Reading(t, values, values[btc].Direction * 3 + values[eth].Direction);
            if (t - window >= start)
            {
                rows.Add(reading);
            }
            else if (t + window < start)
            {
                prior.Add(reading);
            }
        }

        Comparison Compare(int index)
        {
            var count = (decimal)rows.Count;
            var actual = rows.Count(x => x.Values[0].Direction == x.Values[index].Direction);
            var expected = Enumerable.Range(0, 3).Sum(d =>
                rows.Count(x => x.Values[0].Direction == d) / count * (rows.Count(x => x.Values[index].Direction == d) / count));
            return new(input[index].Symbol, Percent(actual / count), Percent(expected));
        }

        var episodes = Episodes(rows).ToLookup(r => r.Pair);
        var candidates = Episodes(prior.Where(x => x.Values.All(v => v.Known))).ToLookup(r => r.Pair);
        Cell MakeCell(int pair)
        {
            var sample = episodes[pair].ToArray();
            var sorted = sample.Select(r => r.Values[0].Return).Order().ToArray();
            decimal? Q(decimal p) => sample.Length == 0 ? null : Percent(Quantile(sorted, p));
            var outcome = Match(sample.LastOrDefault(), candidates[pair], prices, h);
            return new(FormattableString.Invariant($"{h}-{pair}"), Names[pair / 3], Names[pair % 3], sample.Length,
                rows.Count == 0 ? null : Percent(rows.Count(r => r.Pair == pair) / (decimal)rows.Count),
                Q(0.5m), Q(0.25m), Q(0.75m), outcome);
        }
        var matches = rows.Count == 0 ? [] : new[] { btc, eth }.Where(i => i != 0).Select(Compare).ToArray();
        return new(h, rows.Count, Enumerable.Range(0, 9).Select(MakeCell).ToArray(), matches,
            rows.Count(x => x.Values.Any(v => v.Sensitive)));
    }

    private static IEnumerable<Reading> Episodes(IEnumerable<Reading> rows)
    {
        Reading? last = null;
        foreach (var row in rows)
        {
            if (last == null || last.Pair != row.Pair || row.Time != last.Time + Hour)
            {
                yield return row;
            }
            last = row;
        }
    }

    private static Outcome Match(Reading? reference, IEnumerable<Reading> candidates,
        Dictionary<long, decimal> prices, int h)
    {
        var selected = new List<long>();
        var up = new List<long>();
        var down = new List<long>();
        var flat = 0;
        var unknown = 0;
        var span = Hour * h;
        if (reference != null && reference.Values.All(x => x.Known))
        {
            foreach (var item in candidates)
            {
                if (selected.Count > 0 && item.Time - selected[^1] < 2 * span)
                {
                    continue;
                }
                var distance = item.Values.Zip(reference.Values, (a, b) =>
                    (Math.Abs(a.ReturnRank - b.ReturnRank) + Math.Abs(a.AtrRank - b.AtrRank)) / 2).Average();
                if (distance > 0.10m)
                {
                    continue;
                }
                selected.Add(item.Time);
                if (Enumerable.Range(1, h).Any(i => !prices.ContainsKey(item.Time + i * Hour)))
                {
                    unknown++;
                    continue;
                }
                var change = prices[item.Time + span] - prices[item.Time];
                if (change == 0)
                {
                    flat++;
                }
                else
                {
                    (change > 0 ? up : down).Add(item.Time);
                }
            }
        }
        var n = up.Count + down.Count + flat;
        var limit = reference == null ? "Нет наблюдений в выбранном периоде."
            : reference.Values.Any(x => !x.Known) ? "На дату эпизода доступность признаков не подтверждена. Сравнение цен ретроспективное."
            : n < 5 ? "Недостаточно похожих эпизодов с известным исходом." : null;
        var hypothesis = limit != null ? null : up.Count >= 0.6m * n ? "рост" : down.Count >= 0.6m * n ? "снижение" : null;
        Sample Example(long t) => new(t, Enumerable.Range(-h, 2 * h + 1)
            .Select(i => new Point(t + i * Hour, Percent(prices[t + i * Hour] / prices[t] - 1))).ToArray());
        var examples = hypothesis == null ? [] : up.Take(1).Concat(down.Take(1)).Select(Example).ToArray();
        return new(up.Count, down.Count, flat, unknown, selected.ToArray(), examples, limit, hypothesis);
    }
}
