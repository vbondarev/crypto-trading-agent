using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using Simulator.Application.Storage.CandleHistory;
using Simulator.Application.Storage.News;
using Simulator.Application.Storage.Repositories;

namespace Simulator.Application.Studies;

internal static class NewsAnalysis
{
    internal sealed record PhaseWindow(string Phase, long Time, Move? Before, Move? After)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Confirmation? Confirmation { get; init; }
    }
    internal sealed record SourceRole(string Id, string Purpose, string Category, string Competence, bool Trial, string Limitations)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Publisher { get; init; }
        internal static SourceRole Of(NewsChannel channel) =>
            new(channel.Id, channel.Purpose, channel.Category, channel.Competence, channel.Trial, channel.Limitations) { Publisher = channel.Publisher };
    }

    internal sealed record Confirmation(string? Evidence, string Reason);
    internal sealed record Fact(string Key, long Time, Publication.Revision[] Versions)
    {
        public PhaseWindow[] Phases { get; init; } = [];
    }
    internal sealed record Move(decimal Price, decimal? Volume);
    internal sealed record Comparison(string Name, Move? Value, Move? Difference);
    internal sealed record Reaction(Move? Before, Move? After, Comparison[] Comparisons, int Controls, Move? Placebo);
    internal sealed record Entry(Fact Fact, Reaction Reaction, bool Mixed);
    internal sealed record Report(long Start, long End, Publication.Coverage[] Coverage, Entry[] Events, string Summary, Publication.Coverage[]? Acquisition = null)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? ModelLimit { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? SelectionKey { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public SourceRole[]? Roles { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, string>? SourceNames { get; init; }
    }

    private const long Hour = MarketInput.Hour;

    private static bool Eligible(Publication.Revision revision, long end) =>
        revision.Available < end && revision.Observed < end && (revision.Item.Published == null || revision.Item.Published < end) &&
        revision.Item.Source != "BLS-Series" && revision.Item.Phase is not ("Нет точного времени" or "Снимок страницы" or "Значение ряда" or "Запись реестра") &&
        (revision.Item.Source != "Project" || (!string.IsNullOrWhiteSpace(revision.Item.Identity) && revision.Item.Asset != null));

    // Область наблюдения, а не обещание полного архива. Не соединяем наблюдения через пропущенные часы.
    internal static Publication.Coverage[] Coverage(Dictionary<string, long[]> completed, string[] channels, long start, long end)
    {
        return channels.Select(source =>
        {
            var times = (completed.GetValueOrDefault(source) ?? [])
                .Where(t => t >= start && t < end).Distinct().Order().ToArray();
            var windows = new List<Publication.Interval>();
            for (var i = 0; i < times.Length; i++)
            {
                var first = times[i];
                while (i + 1 < times.Length && times[i + 1] - times[i] <= Hour)
                {
                    i++;
                }
                if (times[i] > first)
                {
                    windows.Add(new(first, times[i]));
                }
            }
            var status = windows.Count == 0 ? "Нет последовательных завершённых обходов" :
                "Частичное покрытие. Между завершёнными обходами не более часа, полнота редакций не доказана";
            return new Publication.Coverage(source, status, windows.FirstOrDefault()?.From, windows.LastOrDefault()?.Until)
            {
                Windows = windows.ToArray(),
            };
        }).ToArray();
    }

    internal static Fact[] Select(Publication.Revision[] archive, string[] channels, string symbol, long start, long cutoff, IReadOnlySet<string>? macro = null)
    {
        var asset = symbol.EndsWith("USDT", StringComparison.Ordinal) ? symbol[..^4] : symbol;
        var match = new Regex(@"(?<![A-Z0-9])" + Regex.Escape(asset) + @"(?:USDT)?(?![A-Z0-9])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
        var permitted = archive.Where(x => channels.Contains(x.Item.Source) && Eligible(x, cutoff) &&
                (x.Item.Asset != null ? x.Item.Asset == symbol : (macro?.Contains(x.Item.Source) ?? x.Item.Source is "Fed" or "CPI" or "Jobs") || match.IsMatch(x.Item.Title)))
            .Select(x => x with { Item = PublicationPhases.Classify(x.Item, symbol) })
            .Where(x => x.Item.Phase != "Факт" || x.Item.Occurred < cutoff)
            .OrderBy(x => x.Available).ThenBy(x => x.Id, StringComparer.Ordinal).DistinctBy(x => x.Id).ToArray();
        var originals = permitted.GroupBy(x => x.Item.Url).ToDictionary(x => x.Key, x => x.First());
        var facts = new List<Fact>();
        foreach (var group in PublicationPhases.Group(permitted, symbol))
        {
            var versions = group.Select(x => x.Id != originals[x.Item.Url].Id && x.Item.Phase == "Сообщение"
                ? x with { Item = x.Item with { Phase = "Новая редакция" } } : x).ToArray();
            // Первое сообщение сохраняет приоритет. Внутри периода отдельно видны пересмотр и исполнение
            // события, объявленного до начала исследования. Позднее подтверждение не становится признаком в прошлом.
            var phases = versions.GroupBy(x => (x.Item.Phase, x.Item.Occurred, Revision: x.Id == originals[x.Item.Url].Id ? null : x.Id))
                .Select(g => new PhaseWindow(g.Key.Phase, g.First().Available, null, null))
                .Where(p => p.Time >= start).ToList();
            foreach (var at in versions.Where(v => v.Item.Phase == "Факт").Select(v => v.Item.Occurred!.Value).Distinct())
            {
                if (at >= start && versions.Any(x => x.Item.Phase == "Анонс" && x.Available < at))
                {
                    phases.Add(new("Реализация · ретроспективно", at, null, null));
                }
            }
            if (phases.Count > 0)
            {
                facts.Add(new(versions[0].Id, phases[0].Time, versions) { Phases = phases.OrderBy(p => p.Time).ToArray() });
            }
        }
        return facts.OrderBy(x => x.Time).ThenBy(x => x.Key, StringComparer.Ordinal).ToArray();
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
        bool Covered(long at, string? channel) => coverage.Length > 0 && (channel == null
            ? coverage.All(c => c.Contains(at - 2 * Hour, at + 2 * Hour))
            : coverage.Any(c => c.Source == channel && c.Contains(at - 2 * Hour, at + 2 * Hour)));
        static bool Near(Fact other, long t, long distance) =>
            Math.Abs(other.Time - t) < distance || other.Phases.Any(p => Math.Abs(p.Time - t) < distance);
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
        var completeControls = 0;
        var partialControls = 0;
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
            var channel = fact.Versions.FirstOrDefault(v => v.Available == fact.Time)?.Item.Source;
            var regime = Regime(fact.Time);
            if (regime != null)
            {
                for (long t = fact.Time - 168 * Hour; t >= start + 2 * Hour; t -= 168 * Hour)
                {
                    if (Covered(t, channel) && !facts.Any(x => Near(x, t, 4 * Hour)) && Regime(t) == regime)
                    {
                        controls.Add(t - (fact.Time - after));
                        if (Covered(t, null))
                        {
                            completeControls++;
                        }
                        else
                        {
                            partialControls++;
                        }
                    }
                }
            }
            comparisons.Add(Compare("Похожие периоды", ownMove, Median(controls.Select(t => Movement(own, t, end)))));
            var mixed = facts.Any(other => other.Key != fact.Key && Near(other, fact.Time, 3 * Hour));
            var phases = fact.Phases.Select(p =>
            {
                var floor = p.Time - p.Time % Hour;
                return p with { Before = Window(own, floor - Hour), After = Window(own, floor == p.Time ? floor : floor + Hour) };
            }).ToArray();
            entries.Add(new(fact with { Phases = phases }, new(Window(own, edge - Hour),
                ownMove, comparisons.ToArray(), controls.Count, Median(controls.Where((_, i) => i % 2 == 0)
                    .Select(t => Movement(own, t, end)))), mixed));
        }

        var clean = entries.Where(x => !x.Mixed && x.Reaction.After != null).ToArray();
        var sizes = clean.Select(x => x.Reaction.After!.Price).ToArray();
        var summary = sizes.Length == 0 ? "Нет обособленных событий с полным окном." :
            FormattableString.Invariant($"Рост в {sizes.Count(x => x > 0)} из {sizes.Length} окон. Среднее изменение {sizes.Average():0.##}%.");
        if (sizes.Length > 1 && clean.All(x => x.Reaction.Controls >= 2) && completeControls > 0 && partialControls == 0)
        {
            var excluded = sizes.Select(x => (sizes.Sum() - x) / (sizes.Length - 1)).ToArray();
            summary += FormattableString.Invariant($" При исключении по одному эпизоду от {excluded.Min():0.##}% до {excluded.Max():0.##}%.");
        }
        else
        {
            summary += " Недостаточно покрытия или наблюдений для проверки устойчивости.";
        }
        if (partialControls > 0)
        {
            summary += FormattableString.Invariant($" При требовании наблюдений всех выбранных каналов остаётся {completeControls} из {completeControls + partialControls} контролей. Сравнение ограничено каналом первого сообщения.");
        }
        return new(start, end, coverage, entries.ToArray(), summary);
    }
}
