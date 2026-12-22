using Simulator.Application.Storage;
using System.Text.RegularExpressions;

namespace Simulator.Application.Studies;

internal static class NewsAnalysis
{
    internal sealed record Fact(string Key, long Time, Publication.Revision[] Versions);
    internal sealed record Move(decimal Price, decimal? Volume);
    internal sealed record Comparison(string Name, Move? Value, Move? Difference);
    internal sealed record Reaction(Move? Before, Move? After, Comparison[] Comparisons, int Controls, Move? Placebo);
    internal sealed record Entry(Fact Fact, Reaction Reaction, bool Mixed);
    internal sealed record Report(long Start, long End, Publication.Coverage[] Coverage, Entry[] Events, string Summary);

    private const long Hour = MarketInput.Hour;

    internal static Fact[] Select(Publication.Revision[] archive, string[] channels, string symbol, long start, long cutoff)
    {
        var asset = symbol.EndsWith("USDT", StringComparison.Ordinal) ? symbol[..^4] : symbol;
        var match = new Regex(@"(?<![A-Z0-9])" + Regex.Escape(asset) + @"(?:USDT)?(?![A-Z0-9])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
        var permitted = archive.Where(x => channels.Contains(x.Item.Source) && x.Available < cutoff &&
                (x.Item.Published == null || x.Item.Published < cutoff) &&
                (x.Item.Asset != null ? x.Item.Asset == symbol : x.Item.Source is "Fed" or "CPI" or "Jobs" || match.IsMatch(x.Item.Title)))
            .Where(x => x.Item.Phase != "Факт" || x.Item.Occurred < cutoff)
            .OrderBy(x => x.Available).ThenBy(x => x.Id, StringComparer.Ordinal).ToArray();
        var originals = permitted.GroupBy(x => x.Item.Url).ToDictionary(x => x.Key, x => x.First());
        return permitted.GroupBy(x =>
            {
                var initial = originals[x.Item.Url];
                return initial.Item.Topic ?? initial.Item.Title.Trim().ToUpperInvariant() + "|" +
                    DateTimeOffset.FromUnixTimeMilliseconds(initial.Item.Published ?? initial.Available).UtcDateTime.Date.Ticks;
            })
            .Select(g =>
            {
                var versions = g.DistinctBy(x => x.Id).OrderBy(x => x.Available).ThenBy(x => x.Id, StringComparer.Ordinal).ToArray();
                for (var i = 0; i < versions.Length; i++)
                {
                    var item = versions[i].Item;
                    if (originals[item.Url].Id != versions[i].Id && item.Phase == "Сообщение")
                    {
                        versions[i] = versions[i] with { Item = item with { Phase = "Новая редакция" } };
                    }
                }
                return new Fact(versions[0].Id, versions[0].Available, versions);
            }).Where(x => x.Time >= start).OrderBy(x => x.Time).ThenBy(x => x.Key, StringComparer.Ordinal).ToArray();
    }

    internal static Move? Movement(Dictionary<long, Minute> bars, long at, long end)
    {
        if (!bars.TryGetValue(at, out var bar) || bar.Closed > end || bar.Open is not > 0 || bar.Close == null)
        {
            return null;
        }
        decimal? volume = bars.TryGetValue(at - Hour, out var prior) && prior.Volume > 0
            ? MarketAnalysis.Percent((bar.Volume / prior.Volume - 1) ?? 0) : null;
        return new(MarketAnalysis.Percent(bar.Close.Value / bar.Open.Value - 1), bar.Volume == null ? null : volume);
    }

    private static Move? Median(IEnumerable<Move?> values)
    {
        var known = values.OfType<Move>().ToArray();
        var volume = known.Select(x => x.Volume).OfType<decimal>().Order().ToArray();
        return known.Length == 0 ? null : new(MarketAnalysis.Quantile(known.Select(x => x.Price).Order().ToArray(), 0.5m),
            volume.Length == 0 ? null : MarketAnalysis.Quantile(volume, 0.5m));
    }

    private static Comparison Compare(string name, Move? own, Move? benchmark) => new(name, benchmark,
        own == null || benchmark == null ? null : new(own.Price - benchmark.Price, own.Volume - benchmark.Volume));

    internal static Report Calculate(Fact[] facts, Publication.Coverage[] coverage, MarketInput[] inputs,
        long start, long end, CancellationToken token)
    {
        if (facts.Length == 0)
        {
            return new(start, end, coverage, [], "Нет событий с доказанной доступностью редакции в этом периоде.");
        }
        var data = inputs.ToDictionary(x => x.Symbol, x => x.Hours.ToDictionary(m => m.Opened));
        var own = data[inputs[0].Symbol];
        bool Covered(long at) => coverage.Length > 0 && coverage.All(c => c.From <= at - 2 * Hour && c.Until >= at + 2 * Hour);
        // Режим BTC и диапазон актива берутся из закрытого часа до точки отсчёта.
        (int Direction, int Range)? Regime(long time)
        {
            var previous = time - time % Hour - (time % Hour == 0 ? 2 : 1) * Hour;
            if (!own.TryGetValue(previous, out var bar) || !data["BTCUSDT"].TryGetValue(previous, out var btc) ||
                bar.Available >= time || btc.Available >= time || bar.Open is not > 0 || bar.High == null ||
                bar.Low == null || btc.Open == null || btc.Close == null)
            {
                return null;
            }
            return (Math.Sign(btc.Close.Value - btc.Open.Value), (int)(100 * (bar.High.Value - bar.Low.Value) / bar.Open.Value));
        }

        var entries = new List<Entry>();
        foreach (var fact in facts)
        {
            token.ThrowIfCancellationRequested();
            var edge = fact.Time - fact.Time % Hour;
            var after = fact.Time == edge ? edge : edge + Hour;
            Move? Window(Dictionary<long, Minute> bars, long at)
            {
                var movement = at < start ? null : Movement(bars, at, end);
                return movement != null && at - Hour < start ? movement with { Volume = null } : movement;
            }
            var ownMove = Window(own, after);
            var comparisons = data.Where(x => x.Key != inputs[0].Symbol)
                .Select(x => Compare(x.Key, ownMove, Window(x.Value, after))).ToList();
            var controls = new List<long>();
            var regime = Regime(fact.Time);
            if (regime != null)
            {
                for (long t = fact.Time - 168 * Hour; t >= start + 2 * Hour; t -= 168 * Hour)
                {
                    if (Covered(t) && !facts.Any(x => Math.Abs(x.Time - t) < 4 * Hour) && Regime(t) == regime)
                    {
                        controls.Add(t - (fact.Time - after));
                    }
                }
            }
            comparisons.Add(Compare("Похожие периоды", ownMove, Median(controls.Select(t => Movement(own, t, end)))));
            var mixed = facts.Any(other => other.Key != fact.Key && Math.Abs(other.Time - fact.Time) < 3 * Hour);
            entries.Add(new(fact, new(Window(own, edge - Hour),
                ownMove, comparisons.ToArray(), controls.Count, Median(controls.Where((_, i) => i % 2 == 0)
                    .Select(t => Movement(own, t, end)))), mixed));
        }

        var clean = entries.Where(x => !x.Mixed && x.Reaction.After != null).ToArray();
        var sizes = clean.Select(x => x.Reaction.After!.Price).ToArray();
        var summary = sizes.Length == 0 ? "Нет обособленных событий с полным окном." :
            FormattableString.Invariant($"Рост в {sizes.Count(x => x > 0)} из {sizes.Length} окон. Среднее изменение {sizes.Average():0.##}%.");
        if (sizes.Length > 1 && clean.All(x => x.Reaction.Controls >= 2) && Covered(start + 2 * Hour) && Covered(end - 2 * Hour))
        {
            var excluded = sizes.Select(x => (sizes.Sum() - x) / (sizes.Length - 1)).ToArray();
            summary += FormattableString.Invariant($" При исключении по одному эпизоду от {excluded.Min():0.##}% до {excluded.Max():0.##}%.");
        }
        else
        {
            summary += " Недостаточно покрытия или наблюдений для проверки устойчивости.";
        }
        return new(start, end, coverage, entries.ToArray(), summary);
    }
}
