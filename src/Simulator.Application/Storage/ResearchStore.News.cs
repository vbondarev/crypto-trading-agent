using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace Simulator.Application.Storage;

using Research = Simulator.Contracts.Studies.Research;

internal sealed partial class ResearchStore
{
    internal async Task<NewsRow?> News(string id, CancellationToken token)
    {
        await using var db = Open();
        return await db.Set<NewsRow>().FindAsync([Guid.Parse(id)], token);
    }

    internal async Task<NewsRow?> PinNews(Research run, string sources, string[] evidence, string[] events, ProjectSourceRow[] directory, string report, CancellationToken token, NewsSelection? selection = null)
    {
        await using var db = Open();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await db.LockJournal(-1, token);
        var id = Guid.Parse(run.Id);
        if (!await db.Set<RunRow>().AnyAsync(x => x.Id == id && x.Active && !x.Cancelling && x.SequenceNo == 2 &&
            x.Generation == run.Generation && x.CoordinatorSessionId == run.Session && x.ContextRead && x.MarketDigest == run.MarketDigest, token))
        {
            return null;
        }
        var row = await db.Set<NewsRow>().FindAsync([id], token);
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
                    var epoch = await db.Database.SqlQuery<long>($"""
                        SELECT generation AS "Value" FROM news_epochs WHERE revision={item.Revision}
                        """).SingleOrDefaultAsync(token);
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
                RunId = id, Sources = sources, Evidence = JsonSerializer.Serialize(new { evidence, directory, selection, versions = events.Select(Hash) }, Json),
                Report = report, Digest = Hash(report),
            };
            db.Add(row);
            await db.SaveChangesAsync(token);
        }
        await tx.CommitAsync(token);
        return row;
    }
}
