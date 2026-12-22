using Microsoft.EntityFrameworkCore;
using Simulator.Application.Studies;
using System.Text.Json;

namespace Simulator.Application.Storage;

using Research = Simulator.Contracts.Studies.Research;

internal sealed partial class ResearchStore
{
    internal async Task<ProjectSourceRow[]> Sources(string symbol, CancellationToken token)
    {
        await using var db = Open();
        var rows = await db.Set<ProjectSourceRow>().AsNoTracking()
            .Where(x => x.Symbol == symbol && x.Status == "verified").OrderBy(x => x.Url).ToArrayAsync(token);
        return rows.Select(x => x.Asset).Distinct().Count() == 1 ? rows : [];
    }

    internal async Task Observed(ProjectSourceRow item, long at, CancellationToken token)
    {
        await using var db = Open();
        await db.Set<ProjectSourceRow>().Where(x => x.Symbol == item.Symbol && x.Url == item.Url && x.Asset == item.Asset &&
            x.Host == item.Host && x.Format == item.Format && x.Status == "verified" && x.Proof == item.Proof &&
            (x.LastSuccess == null || x.LastSuccess < at)).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastSuccess, at), token);
    }

    internal async Task<string[]> Archive(Publication[] items, long observed, CancellationToken token)
    {
        await using var db = Open();
        var bodies = items.Select(x => JsonSerializer.Serialize(x, Json)).Distinct().ToArray();
        var ids = bodies.Select(Hash).ToArray();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        foreach (var body in bodies.OrderBy(Hash))
        {
            var key = Hash(body);
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO publication_versions (id, body, observed, available) VALUES ({key}, {body}, {observed}, {observed}) ON CONFLICT DO NOTHING", token);
        }
        await tx.CommitAsync(token);
        return ids;
    }

    internal async Task<Publication.Revision[]> Revisions(long before, CancellationToken token)
    {
        await using var db = Open();
        var rows = await db.Set<PublicationRow>().AsNoTracking().Where(x => x.Available < before).ToArrayAsync(token);
        return rows.Select(x => new Publication.Revision(x.Id, JsonSerializer.Deserialize<Publication>(x.Body, Json)!,
            x.Observed, x.Available, "Первое наблюдение этой редакции в архиве")).ToArray();
    }

    internal async Task<NewsRow?> News(string id, CancellationToken token)
    {
        await using var db = Open();
        return await db.Set<NewsRow>().FindAsync([Guid.Parse(id)], token);
    }

    internal async Task<NewsRow?> PinNews(Research run, string sources, string[] evidence, string[] events, ProjectSourceRow[] directory, string report, CancellationToken token)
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
            foreach (var body in events)
            {
                await db.Database.ExecuteSqlAsync(
                    $"INSERT INTO event_versions (id, body) VALUES ({Hash(body)}, {body}) ON CONFLICT DO NOTHING", token);
            }
            row = new NewsRow
            {
                RunId = id, Sources = sources, Evidence = JsonSerializer.Serialize(new { evidence, directory, versions = events.Select(Hash) }, Json),
                Report = report, Digest = Hash(report),
            };
            db.Add(row);
            await db.SaveChangesAsync(token);
        }
        await tx.CommitAsync(token);
        return row;
    }
}
