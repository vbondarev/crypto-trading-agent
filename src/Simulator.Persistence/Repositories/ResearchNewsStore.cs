using Simulator.Application.Storage.Repositories;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Simulator.Application.Studies;
using Simulator.Persistence.Database;
using Simulator.Persistence.Entities;
using Simulator.Application.Storage.News;

namespace Simulator.Persistence.Repositories;

using Research = Simulator.Contracts.Studies.Research;

internal sealed class ResearchNewsStore(ResearchDb db) : IResearchNews
{
    public async Task<NewsSelection> SelectNewsAsync(string symbol, CancellationToken token, Guid? runId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);
        var directory = await NewsDirectoryQuery.ReadAsync(db, symbol, runId, token);
        return NewsSelection.Create(directory.Storage, directory.Generation, directory.Entries, token);
    }

    public async Task<PinnedNews?> News(string id, CancellationToken token)
    {
        return await db.Set<NewsRow>().AsNoTracking().SingleOrDefaultAsync(x => x.RunId == Guid.Parse(id), token) is { } row ? Map(row) : null;
    }

    public async Task<NewsSelection.Request?> RequestAsync(string run, CancellationToken token)
    {
        return await RequestAsync(db, Guid.Parse(run), token);
    }

    private static async Task<NewsSelection.Request?> RequestAsync(ResearchDb db, Guid id, CancellationToken token)
    {
        var snapshot = await db.Database.SqlQuery<string>($"""
            SELECT snapshot AS "Value" FROM news_requests WHERE run_id={id}
            """).SingleOrDefaultAsync(token);
        return snapshot == null ? null : JsonSerializer.Deserialize<NewsSelection.Request>(snapshot, Json)
            ?? throw new InvalidDataException();
    }

    public async Task<PinnedNews?> WithRequestAsync(Research run, NewsSelection.Request proposed,
        Func<NewsSelection.Request, Task<PinnedNews?>> collect, CancellationToken token)
    {
        // Session lock outlives the short snapshot transaction. No journal/row locks over HTTP.
        var id = Guid.Parse(run.Id);
        await db.Database.OpenConnectionAsync(token);
        try
        {
            return await CollectLockedAsync(id, run, proposed, collect, token);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private async Task<PinnedNews?> CollectLockedAsync(Guid id, Research run, NewsSelection.Request proposed,
        Func<NewsSelection.Request, Task<PinnedNews?>> collect, CancellationToken token)
    {
        // Не прерываем чтение результата неблокирующего захвата между сервером и finally.
        token.ThrowIfCancellationRequested();
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT pg_try_advisory_lock(233,hashtext({id}::text)) AS "Value"
            """).SingleAsync(CancellationToken.None))
        {
            return null;
        }
        try
        {
            token.ThrowIfCancellationRequested();
            NewsSelection.Request? saved;
            await using (var tx = await db.Database.BeginTransactionAsync(token))
            {
                await db.LockJournal(ResearchDb.ResearchJournalLock, token);
                if (!await db.Set<RunRow>().AnyAsync(x => x.Id == id && x.Active && !x.Cancelling && x.SequenceNo == 2 &&
                    x.Generation == run.Generation && x.CoordinatorSessionId == run.Session && x.ContextRead &&
                    x.MarketDigest == run.MarketDigest, token))
                {
                    return null;
                }
                if (await db.Set<NewsRow>().AsNoTracking().SingleOrDefaultAsync(x => x.RunId == id, token) is { } existing)
                {
                    return Map(existing);
                }
                await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock_shared(231,1)", token);
                var body = JsonSerializer.Serialize(proposed, Json);
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO news_requests(run_id,snapshot)
                    SELECT {id},{body} FROM news_directory WHERE generation={proposed.Selection.Generation}
                        AND storage_id={proposed.Selection.Storage}
                    ON CONFLICT DO NOTHING
                    """, token);
                saved = await RequestAsync(db, id, token);
                await tx.CommitAsync(token);
            }
            return saved == null || saved.Selection.Generation != proposed.Selection.Generation ||
                saved.Selection.Storage != proposed.Selection.Storage ||
                !saved.Selection.Channels.Select(x => x.Id).SequenceEqual(proposed.Selection.Channels.Select(x => x.Id))
                ? null : await collect(saved);
        }
        finally
        {
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock(233,hashtext({id}::text))", CancellationToken.None);
        }
    }

    public async Task<PinnedNews?> PinNews(Research run, string sources, string[] evidence, string[] events, ProjectSource[] directory, string report, CancellationToken token, NewsSelection? selection = null, Publication.SeriesMatch[]? series = null)
    {
        using var write = db.BeginWrite();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await db.LockJournal(ResearchDb.ResearchJournalLock, token);
        var id = Guid.Parse(run.Id);
        if (!await db.Set<RunRow>().AnyAsync(x => x.Id == id && x.Active && !x.Cancelling && x.SequenceNo == 2 &&
            x.Generation == run.Generation && x.CoordinatorSessionId == run.Session && x.ContextRead && x.MarketDigest == run.MarketDigest, token))
        {
            return null;
        }
        var row = await db.Set<NewsRow>().AsNoTracking().SingleOrDefaultAsync(x => x.RunId == id, token);
        if (row == null)
        {
            if (selection != null)
            {
                await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock_shared(231,1)", token);
                var current = await db.Database.SqlQuery<long>($"""
                    SELECT generation AS "Value" FROM news_directory WHERE storage_id={selection.Storage}
                    """).SingleOrDefaultAsync(token);
                if (current != selection.Generation)
                {
                    return null;
                }
                foreach (var item in selection.Channels.OrderBy(x => x.Revision))
                {
                    await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock_shared(232,hashtext({item.Revision}::text))", token);
                    var epoch = await DatabaseAccess.ReadNewsEpochAsync(db, item.Revision, token);
                    if (epoch != item.Epoch)
                    {
                        return null;
                    }
                }
            }
            foreach (var body in events)
            {
                await db.Database.ExecuteSqlAsync(
                    $"INSERT INTO event_versions (id, body) VALUES ({Hash(body)}, {body}) ON CONFLICT DO NOTHING", token);
            }
            row = new NewsRow
            {
                RunId = id, Sources = sources, Evidence = JsonSerializer.Serialize(new { evidence, directory, selection, series, versions = events.Select(Hash) }, Json),
                Report = report, Digest = Hash(report),
            };
            db.Add(row);
            await db.SaveChangesAsync(token);
        }
        await tx.CommitAsync(token);
        return Map(row);
    }

    private static PinnedNews Map(NewsRow row) => new(row.Sources, row.Evidence, row.Report, row.Digest);
}
