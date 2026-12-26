using System.Collections.Immutable;
using Simulator.Application.Studies;

namespace Simulator.Application.Storage.News;

internal sealed record NewsDay(ImmutableArray<Publication.Revision> Versions, ImmutableArray<NewsDay.Claim> Facts,
    ImmutableArray<NewsDay.Scan> Coverage)
{
    internal sealed record Claim(string Id, string Evidence, string Author, string Action, string Scope, string Phase,
        long At, long Available, string? Supersedes, bool Withdrawn);
    internal sealed record Scan(long From, long Until, long Observed, long Expires, bool Complete, string Reason, int Pages, int Items);

    internal const long Width = 86400000;
    internal static long Start(long at) => at - ((at % Width) + Width) % Width;

    internal long Weight => 1024L +
        Versions.Sum(x => 1536L + 2L * ((x.Item.Record?.PublishedAs?.Length ?? 0) + (x.Item.Record?.Replaces?.Length ?? 0) +
            (x.Item.Observation?.Provider.Length ?? 0) + (x.Item.Observation?.Agency.Length ?? 0) +
            (x.Item.Observation?.Series.Length ?? 0) + (x.Item.Observation?.OriginSeries?.Length ?? 0) +
            (x.Item.Observation?.Unit?.Length ?? 0) + x.Item.Text.Length + x.Item.Url.Length + x.Item.Title.Length + x.Item.Author.Length +
            x.Item.Source.Length + x.Item.Phase.Length + (x.Item.Topic?.Length ?? 0) + (x.Item.Identity?.Length ?? 0) +
            (x.Item.Asset?.Length ?? 0) + x.Proof.Length + x.Id.Length)) +
        Facts.Sum(x => 512L + 2L * (x.Id.Length + x.Evidence.Length + x.Author.Length + x.Action.Length + x.Scope.Length +
            x.Phase.Length + (x.Supersedes?.Length ?? 0))) + Coverage.Sum(x => 256L + 2L * x.Reason.Length);
}
