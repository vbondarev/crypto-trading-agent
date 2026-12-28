using static Simulator.Application.Studies.PriceStructure;

namespace Simulator.Application.Studies;

internal static partial class Outcomes
{
    internal sealed record Study(Dictionary<string, Result> Scales, Link[] Links, Delisting? Delisting)
    {
        public int Groups => Links.Select(l => l.Group).Distinct().Count();
    }

    internal static Delisting? Confirmed(NewsAnalysis.Report news, string symbol)
    {
        var facts = (from entry in news.Events
                     from phase in entry.Fact.Phases
                     where phase.Phase is "Факт" or "Реализация · ретроспективно"
                     from version in entry.Fact.Versions
                     where phase.Confirmation?.Evidence == version.Id
                     let item = version.Item
                     where item is { Phase: "Факт", Occurred: not null, Published: not null } &&
                           item.Topic == FormattableString.Invariant($"BYBIT/{symbol}/PERPETUAL CONTRACT/delist/{item.Occurred}") &&
                           (item.Asset == null || item.Asset == symbol) && item.Occurred <= item.Published
                     let known = Math.Max(version.Available, Math.Max(version.Observed, item.Published!.Value))
                     where known < news.End && item.Occurred >= news.Start
                     select new Delisting(item.Occurred!.Value, known, version.Id)).OrderBy(x => x.Known).ToArray();
        return facts.Select(x => x.Time).Distinct().Take(2).Count() == 1 ? facts[0] : null;
    }

    internal static async Task<Study> Analyze(Report report, NewsAnalysis.Report news, StructureOptions options,
        Func<int, Task> progress, CancellationToken token)
    {
        var termination = Confirmed(news, report.Symbol);
        var results = new Dictionary<string, Result>();
        foreach (var scale in report.Scales)
        {
            token.ThrowIfCancellationRequested();
            results.Add(scale.Name, Evaluate(scale, options, termination, token));
            await progress(report.Scales.Length + results.Count);
        }
        var links = Connect(report.Scales.Select(s => (s, results[s.Name])), token);
        return new(results, links, termination);
    }
}
