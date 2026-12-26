using Microsoft.EntityFrameworkCore;
using Simulator.Persistence.Database;
using Simulator.Application.Storage.News;

namespace Simulator.Persistence.Repositories;

internal static class NewsDirectoryQuery
{
    internal static async Task<(Guid Storage, long Generation, NewsDirectoryEntry[] Entries)> ReadAsync(
        ResearchDb db, string symbol, Guid? runId, CancellationToken token)
    {
        await using var read = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, token);
        var version = await db.NewsDirectory
            .Select(d => new { d.StorageId, d.Generation }).SingleAsync(token);
        var instruments = InstrumentStore.Query(db, symbol);
        if (runId is { } id)
        {
            instruments = instruments.Where(i => db.ResearchRuns.Any(r => r.Id == id && r.InstrumentId == i.Id));
        }
        var coinId = await instruments
            .Join(db.Coins, i => i.Id, c => c.InstrumentId, (_, c) => (long?)c.Id)
            .SingleOrDefaultAsync(token);
        var asset = coinId.HasValue ? ProjectLink.Asset(coinId.Value) : null;
        var links = db.ProjectSources.Where(l => l.Symbol == symbol && l.Asset == asset);
        var rows = db.NewsChannels
            .Join(db.NewsPublishers, c => c.Publisher, p => p.Id, (c, p) => new { Channel = c, Publisher = p })
            .LeftJoin(db.NewsEpochs, x => x.Channel.Revision, e => e.Revision,
                (x, e) => new { x.Channel, x.Publisher, Epoch = e == null ? 0L : e.Generation })
            .LeftJoin(links,
                x => new { ChannelId = (string?)x.Channel.Id, x.Channel.Url, x.Channel.Format },
                l => new { l.ChannelId, l.Url, l.Format },
                (x, l) => new { x.Channel, x.Publisher, x.Epoch, Link = l })
            .OrderBy(x => x.Channel.Id)
            .Select(x => new
            {
                Host = x.Link == null ? null : x.Link.Host,
                Entry = new NewsDirectoryEntry(x.Channel.Id, x.Publisher.Id, x.Publisher.Name, x.Publisher.Category,
                    x.Publisher.Purpose, x.Publisher.Competence, x.Publisher.Reserve, x.Channel.Topic, x.Channel.Format,
                    x.Channel.Url, x.Channel.Parameters, x.Channel.Revision, x.Epoch, x.Channel.Limitations,
                    x.Channel.Enabled, x.Channel.Automatic, x.Channel.Verification, x.Channel.Proof,
                    x.Link!.Asset, x.Link.Status, x.Link.Proof),
            });
        var entries = new List<NewsDirectoryEntry>();
        await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(token))
        {
            var entry = row.Entry;
            if (row.Host != null && !ProjectLink.MatchesHost(row.Host, entry.Url))
            {
                entry = entry with { Asset = null, LinkStatus = null, LinkProof = null };
            }
            entries.Add(entry);
        }
        await read.CommitAsync(token);
        return (version.StorageId, version.Generation, entries.ToArray());
    }
}
