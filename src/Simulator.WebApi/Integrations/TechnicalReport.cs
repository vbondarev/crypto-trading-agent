using System.Text.Json;
using static Simulator.Application.Studies.PriceStructure;

namespace Simulator.WebApi.Integrations;

internal sealed record TechnicalReport(Report Structure, bool NewsGap, string Conclusion)
{
    internal static TechnicalReport Compose(Report report, MarketAnalysis.Report market, NewsAnalysis.Report events, string assessment)
    {
        var gap = events.Coverage.Length == 0 || events.Coverage.Any(c => !c.Contains(report.Start, report.End));
        var changes = market.Chart.Select(s => s.Symbol + " " +
            (s.Week is { } value ? FormattableString.Invariant($"{value:+0.00;-0.00;0.00}%") : "нет данных"));
        var latest = report.Comparisons.LastOrDefault();
        var methodsDiffer = report.Scales.Any(s => s.Samples.LastOrDefault()?.Agree == false);
        var trends = report.Scales.Select(s => s.Name + " " + (s.Samples.LastOrDefault() is { } sample
            ? sample.Basic.State + " / " + sample.Filtered.State : "нет данных"));
        var conclusion = "За неделю до начала периода — " + string.Join(", ", changes) + ". " + assessment +
            (gap ? " Покрытие новостей неполное." : "") +
            " Структура (базовая / ATR) — " + string.Join(", ", trends) + ". " +
            (latest?.BasicAgreement == false || latest?.FilteredAgreement == false ? "Оценки масштабов различаются. " : "") +
            (methodsDiffer ? "Базовая оценка и фильтр ATR расходятся. " : "") +
            (report.Scales.Any(s => s.Warning != null) ? "Есть ограничения истории свечей. " : "") +
            "Причинная связь с событиями не установлена.";
        return new(report, gap, conclusion);
    }

    internal object Summary(string digest) => new
    {
        digest, Structure.Run, Structure.Revision, Structure.Rules, Structure.Start, Structure.End,
        NewsGap, Conclusion, comparison = Structure.Comparisons.LastOrDefault(), groups = Structure.Groups.Values.Distinct().Count(),
        scales = Structure.Scales.Select(s => new
        {
            s.Name, s.Warning, latest = s.Samples.LastOrDefault(), bars = s.Samples.Length,
            basicUnknown = s.Samples.Count(t => t.Basic.High == null || t.Basic.Low == null),
            filteredUnknown = s.Samples.Count(t => t.Filtered.High == null || t.Filtered.Low == null),
            s.Coverage, levels = s.Zones.GroupBy(z => z.Rule).Select(g => new
            {
                rule = g.Key, active = g.Count(z => z.Until == null), versions = g.Count(),
            }),
        }),
    };

    internal static TechnicalReport Decode(string json) =>
        JsonSerializer.Deserialize<TechnicalReport>(json, ResearchProtocol.Json)!;
}
