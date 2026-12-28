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
        // Восстанавливаем начало пограничного часа только из закреплённого контекста.
        // Внутри периода сохраняем первую публикацию, даже если позже пришла поправка.
        async IAsyncEnumerable<Minute> Minutes()
        {
            foreach (var edge in MarketInput.StartEdge(input.Boundaries, start))
            {
                yield return edge;
            }
            await foreach (var minute in history.FirstPublished(symbol, start, end, revision, token))
            {
                yield return minute;
            }
        }
        var quarters = await CandleAggregator.Aggregate(Minutes(), Interval("M15"), end, token).ToArrayAsync(token);
        var hours = earlier.Where(h => h.Opened >= minimum && h.Closed <= start &&
                h.Closed - h.Opened == MarketInput.Hour && h.Available <= start)
            .Concat(Aggregate(quarters, Interval("M15"), MarketInput.Hour)).OrderBy(h => h.Opened).ToArray();
        var scales = new List<Scale>();
        var offset = 0;
        foreach (var name in options.Scales)
        {
            token.ThrowIfCancellationRequested();
            var width = Interval(name);
            var candles = name == "M15" ? quarters.Where(q => q.Opened >= start) : Aggregate(hours, MarketInput.Hour, width);
            var scale = Calculate(name, candles, start, end, options, offset, token);
            scales.Add(input.Incomplete ? scale with
            {
                Warning = "Неполный ранний контекст" + (scale.Warning == null ? "" : ". " + scale.Warning),
            } : scale);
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
        return new(run.Id, symbol, run.DataVersion, input.Digest, options.Fingerprint, start, end, result, groups, "structure-2") { Comparisons = Compare(result) };
    }

    private static IEnumerable<Minute> Aggregate(Minute[] hours, long unit, long width)
    {
        foreach (var bucket in hours.GroupBy(h => h.Opened / width))
        {
            var first = bucket.First();
            var last = bucket.Last();
            if (first.Opened % width == 0 && last.Closed - first.Opened == width && bucket.Count() * unit == width)
            {
                yield return first with { Closed = last.Closed, Close = last.Close, Available = bucket.Max(h => h.Available),
                    High = bucket.Max(h => h.High), Low = bucket.Min(h => h.Low) };
            }
        }
    }
}
