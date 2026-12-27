using System.Globalization;
using static Simulator.Application.Studies.PriceStructure;

namespace Simulator.WebApi.Integrations;

internal sealed partial class MarketSource
{
    internal async Task<Report> Structure(Research run, StructureOptions options,
        Func<int, Task> progress, CancellationToken token)
    {
        var symbol = run.Conditions.Symbol;
        var start = run.Conditions.Start.ToUnixTimeMilliseconds();
        var end = run.Conditions.End.ToUnixTimeMilliseconds();
        var revision = long.Parse(run.DataVersion!.Split('-')[0], CultureInfo.InvariantCulture);
        var earlier = await store.Earlier(run, symbol, history, token);
        var input = await MarketInput.Read(history, run, symbol, earlier, run.MarketCursor?.Gaps.Contains(symbol) != false, token);
        var minimum = start - 60L * Interval("D1");
        var hours = input.Hours.Where(h => h.Opened >= minimum).OrderBy(h => h.Opened).ToArray();
        var scales = new List<Scale>();
        var offset = 0;
        foreach (var name in options.Scales)
        {
            token.ThrowIfCancellationRequested();
            var width = Interval(name);
            IEnumerable<Minute> candles;
            if (name == "M15")
            {
                var minutes = history.Read(symbol, start, end, revision, token, end, end);
                candles = await CandleAggregator.Aggregate(minutes, width, end, token).ToArrayAsync(token);
            }
            else
            {
                candles = GroupHours(hours, width);
            }
            var scale = Calculate(name, candles, start, end, options, offset, token);
            scales.Add(scale);
            offset += scale.Legs.Length;
            await progress(scales.Count);
        }
        var groups = Group(scales.SelectMany(s => s.Legs));
        var result = scales.Select(s => s with
        {
            Coverage = s.Coverage.Select(c => c with
            {
                Groups = s.Legs.Where(l => l.Rule == c.Rule).Select(l => groups[l.Id]).Distinct().Count(),
            }).ToArray(),
        }).ToArray();
        return new(run.Id, symbol, run.DataVersion, input.Digest, options.Fingerprint, start, end, result, groups);
    }

    private static IEnumerable<Minute> GroupHours(Minute[] hours, long width)
    {
        foreach (var bucket in hours.GroupBy(h => h.Opened / width))
        {
            var first = bucket.First();
            var last = bucket.Last();
            if (first.Opened % width == 0 && last.Closed - first.Opened == width && bucket.Count() * MarketInput.Hour == width)
            {
                yield return first with { Closed = last.Closed, Close = last.Close, Available = bucket.Max(h => h.Available),
                    High = bucket.Max(h => h.High), Low = bucket.Min(h => h.Low) };
            }
        }
    }
}
