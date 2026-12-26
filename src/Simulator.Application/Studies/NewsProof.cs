using Simulator.Application.Storage.News;
using Simulator.Application.Storage.Repositories;

namespace Simulator.Application.Studies;

internal static class NewsProof
{
    internal static string DocumentId(NewsChannel channel, string url) =>
        // A publisher can retract a specialist bulletin in its general feed. Topic and
        // feed revision identify the delivery route, not the authority over the document.
        ResearchStore.Hash(System.Text.Json.JsonSerializer.Serialize(new
        {
            channel.Publisher, channel.Competence, channel.Category, channel.Asset,
            document = new Uri(url).GetLeftPart(UriPartial.Query),
        }));

    internal static NewsAnalysis.Confirmation Check(NewsAnalysis.Fact fact, NewsAnalysis.PhaseWindow phase,
        NewsChannel[] channels, List<NewsDay.Claim> claims, string symbol, long cutoff)
    {
        var execution = phase.Phase == "Реализация · ретроспективно";
        var expected = execution ? "Факт" : phase.Phase;
        foreach (var version in fact.Versions)
        {
            var item = version.Item;
            if (version.Available >= cutoff || version.Observed >= cutoff || item.Published is not { } at ||
                at >= cutoff || at > version.Observed || item.Phase != expected ||
                (execution ? item.Occurred != phase.Time : version.Available != phase.Time) ||
                item.Asset != null && item.Asset != symbol || !Uri.TryCreate(item.Url, UriKind.Absolute, out var link) ||
                link.Scheme != "https" || !link.IsDefaultPort || link.UserInfo.Length != 0)
            {
                continue;
            }
            var channel = channels.SingleOrDefault(x => x.Id == item.Source);
            if (channel is not { Purpose: "primary", Trial: false } || channel.Proof.Length == 0)
            {
                continue;
            }
            var evidence = claims.FirstOrDefault(x => x.Evidence == version.Id && x.Author == channel.Publisher &&
                x.Action == item.Title && x.Scope == (channel.Asset ?? channel.Topic) && x.Available < cutoff &&
                x.At == at && !x.Withdrawn && x.Phase == expected);
            if (evidence == null || claims.Any(x => x.Available < cutoff && x.Author == channel.Publisher &&
                    (x.Supersedes == evidence.Id && x.Scope == evidence.Scope ||
                     x.Supersedes != null && x.Supersedes == DocumentId(channel, item.Url) &&
                        (channel.Asset == null || x.Scope == evidence.Scope) && x.At >= at)) ||
                fact.Versions.Any(v => v.Item.Url == item.Url && v.Id != version.Id && v.Available >= version.Available && v.Available < cutoff))
            {
                continue;
            }
            if (expected is "Анонс" or "Факт" or "Перенос")
            {
                var parts = item.Topic?.Split('/');
                if (parts is not { Length: 5 } || parts[1] != symbol || parts[2] != "PERPETUAL CONTRACT" ||
                    channel.Competence != $"venue:{parts[0]}:{parts[2]}" ||
                    !string.Equals(item.Author, parts[0], StringComparison.OrdinalIgnoreCase) ||
                    (expected == "Факт" && (item.Occurred == null || item.Occurred > at || item.Occurred >= cutoff)))
                {
                    continue;
                }
            }
            else if (expected != "Сообщение" || channel.Category != "macro" ||
                !channel.Competence.StartsWith("release:/", StringComparison.Ordinal) ||
                !link.AbsolutePath.StartsWith(channel.Competence["release:".Length..], StringComparison.Ordinal) ||
                channel.Format is not ("rss" or "atom") || link.IdnHost != new Uri(channel.Url).IdnHost ||
                item.Title.Contains("op-ed", StringComparison.OrdinalIgnoreCase) ||
                item.Title.Contains("review", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            return new(version.Id, "Подтверждено только это сообщение в указанной области");
        }
        return new(null, "До границы исследования нет однозначного прямого доказательства этой фазы");
    }
}
