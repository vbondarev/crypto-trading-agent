using Microsoft.EntityFrameworkCore;
using Simulator.Persistence.Entities;
using Simulator.Persistence.Database;
using Simulator.Application.Storage.News;

namespace Simulator.Persistence.Repositories;

internal static class NewsDirectoryQuery
{
    internal static async Task<(Guid Storage, long Generation, NewsDirectoryEntry[] Entries)> ReadAsync(
        ResearchDb db, string symbol, Guid? runId, CancellationToken token)
    {
        await using var read = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, token);
        var version = await db.Set<NewsDirectoryRow>()
            .Select(d => new { d.StorageId, d.Generation }).SingleAsync(token);
        var instruments = InstrumentStore.Query(db, symbol);
        if (runId is { } id)
        {
            instruments = instruments.Where(i => db.Set<RunRow>().Any(r => r.Id == id && r.InstrumentId == i.Id));
        }
        var coinId = await instruments
            .Join(db.Set<CoinRow>(), i => i.Id, c => c.InstrumentId, (_, c) => (long?)c.Id)
            .SingleOrDefaultAsync(token);
        var asset = coinId.HasValue ? FormattableString.Invariant($"coin:{coinId.Value}") : null;
        var entries = await db.Database.SqlQuery<NewsDirectoryEntry>($"""
            SELECT c.id AS "Id", p.id AS "Publisher", p.name AS "Name", p.category AS "Category",
                p.purpose AS "Purpose", p.competence AS "Competence", p.reserve AS "Reserve",
                c.topic AS "Topic", c.format AS "Format", c.url AS "Url", c.parameters::text AS "Parameters",
                c.revision AS "Revision", coalesce(e.generation,0) AS "Epoch", c.limitations AS "Limitations",
                c.enabled AS "Enabled", c.automatic AS "Automatic", c.verification AS "Verification",
                c.proof AS "Proof", l.asset AS "Asset", l.status AS "LinkStatus", l.proof AS "LinkProof"
            FROM news_channels c JOIN news_publishers p ON p.id=c.publisher
            LEFT JOIN news_epochs e ON e.revision=c.revision
            LEFT JOIN project_sources l ON l.symbol={symbol} AND l.asset={asset}::text
                AND l.channel_id=c.id AND l.url=c.url AND l.format=c.format
                AND lower(l.host)=lower(split_part(c.url,'/',3))
            ORDER BY c.id
            """).ToArrayAsync(token);
        await read.CommitAsync(token);
        return (version.StorageId, version.Generation, entries);
    }
}
