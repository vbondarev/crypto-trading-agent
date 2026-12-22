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
                $"INSERT INTO publication_versions (id, body) VALUES ({key}, {body}) ON CONFLICT DO NOTHING", token);
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO publication_observations (publication_id, observed) VALUES ({key}, {observed}) ON CONFLICT DO NOTHING", token);
        }
        await tx.CommitAsync(token);
        return ids;
    }

    internal async Task RecordCoverage(string source, long started, long completed, int pages, int publications, CancellationToken token)
    {
        if (source is not ("Bybit" or "OKX") || started > completed || publications < 0 ||
            pages != (publications == 0 ? 1 : (publications - 1) / 20 + 1))
        {
            throw new InvalidDataException();
        }
        await using var db = Open();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO coverage_scans (source, started, completed, pages, publications)
            VALUES ({source}, {started}, {completed}, {pages}, {publications}) ON CONFLICT DO NOTHING
            """, token);
    }

    internal async Task<Dictionary<string, long[]>> CoverageTimes(long before, string symbol, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);
        // Биржевые списки общие для всех инструментов. Для адресов проекта полнота не установлена.
        await using var db = Open();
        var rows = await db.Set<CoverageScanRow>().AsNoTracking()
            .Where(x => (x.Source == "Bybit" || x.Source == "OKX") && x.Started <= x.Completed && x.Completed < before)
            .OrderBy(x => x.Completed).Select(x => new { x.Source, x.Completed }).ToArrayAsync(token);
        return rows.GroupBy(x => x.Source).ToDictionary(g => g.Key, g => g.Select(x => x.Completed).ToArray());
    }

    internal async Task<Dictionary<string, long[]>> ObservationTimes(long before, CancellationToken token)
    {
        await using var db = Open();
        var observations = await db.Set<PublicationObservationRow>().AsNoTracking()
            .Where(x => x.Observed < before).OrderBy(x => x.Observed).ToArrayAsync(token);
        return observations.GroupBy(x => x.PublicationId).ToDictionary(g => g.Key, g => g.Select(x => x.Observed).ToArray());
    }

    internal async Task<Publication.Revision[]> Revisions(long before, CancellationToken token)
    {
        await using var db = Open();
        // Два клиента могут завершить запись в обратном порядке. Сохраняем все наблюдения, время берём по получению.
        var first = db.Set<PublicationObservationRow>().Where(x => x.Observed < before)
            .GroupBy(x => x.PublicationId).Select(g => new { Id = g.Key, Observed = g.Min(x => x.Observed) });
        var rows = await (from publication in db.Set<PublicationRow>()
                          join observation in first on publication.Id equals observation.Id
                          select new { publication.Id, publication.Body, observation.Observed }).ToArrayAsync(token);
        return rows.Select(x => new Publication.Revision(x.Id, JsonSerializer.Deserialize<Publication>(x.Body, Json)!,
            x.Observed, x.Observed, "Первое наблюдение этой редакции в архиве")).ToArray();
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
