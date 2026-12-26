using Simulator.Persistence.Database;
using Simulator.Application.Storage.News;
using Microsoft.EntityFrameworkCore;
using Simulator.Application.Studies;
using System.Text.Json;
using static Simulator.Contracts.Studies.ResearchProtocol;
using Simulator.Persistence.Entities;

namespace Simulator.Postgres.Tests;

// #228 compatibility fixtures and independent inspection of committed observations.
// The application accesses public news only through NewsCache.
internal static class LegacyNewsFixture
{
    internal static async Task<ProjectSource[]> Sources(this ResearchDbFactory contexts, string symbol, CancellationToken token)
    {
        await using var db = contexts.Open();
        var rows = await db.Set<ProjectSourceRow>().AsNoTracking()
            .Where(x => x.Symbol == symbol && x.Status == "verified").OrderBy(x => x.Url).ToArrayAsync(token);
        return rows.Select(x => x.Asset).Distinct().Count() == 1 ? rows.Select(x => new ProjectSource(x.Symbol, x.Asset, x.Url, x.Host, x.Format, x.Proof, x.Status, x.LastSuccess)).ToArray() : [];
    }

    internal static async Task Observed(this ResearchDbFactory contexts, ProjectSource item, long at, CancellationToken token)
    {
        await using var db = contexts.Open();
        await db.Set<ProjectSourceRow>().Where(x => x.Symbol == item.Symbol && x.Url == item.Url && x.Asset == item.Asset &&
            x.Host == item.Host && x.Format == item.Format && x.Status == "verified" && x.Proof == item.Proof &&
            (x.LastSuccess == null || x.LastSuccess < at)).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastSuccess, at), token);
    }

    internal static async Task<string[]> Archive(this ResearchDbFactory contexts, Publication[] items, long observed, CancellationToken token)
    {
        await using var db = contexts.Open();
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

    internal static async Task RecordCoverage(this ResearchDbFactory contexts, string source, long started, long completed, int pages, int publications, CancellationToken token)
    {
        if (source is not ("Bybit" or "OKX") || started > completed || publications < 0 ||
            pages != (publications == 0 ? 1 : (publications - 1) / 20 + 1))
        {
            throw new InvalidDataException();
        }
        await using var db = contexts.Open();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO coverage_scans (source, started, completed, pages, publications)
            VALUES ({source}, {started}, {completed}, {pages}, {publications}) ON CONFLICT DO NOTHING
            """, token);
    }

    internal static async Task<Dictionary<string, long[]>> CoverageTimes(this ResearchDbFactory contexts, long before, string symbol, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);
        // Биржевые списки общие для всех инструментов. Для адресов проекта полнота не установлена.
        await using var db = contexts.Open();
        var rows = await db.Set<CoverageScanRow>().AsNoTracking()
            .Where(x => (x.Source == "Bybit" || x.Source == "OKX") && x.Started <= x.Completed && x.Completed < before)
            .OrderBy(x => x.Completed).Select(x => new { x.Source, x.Completed }).ToArrayAsync(token);
        return rows.GroupBy(x => x.Source).ToDictionary(g => g.Key, g => g.Select(x => x.Completed).ToArray());
    }

    internal static async Task<Dictionary<string, long[]>> ObservationTimes(this ResearchDbFactory contexts, long before, CancellationToken token)
    {
        await using var db = contexts.Open();
        var observations = await db.Set<PublicationObservationRow>().AsNoTracking()
            .Where(x => x.Observed < before).OrderBy(x => x.Observed).ToArrayAsync(token);
        return observations.GroupBy(x => x.PublicationId).ToDictionary(g => g.Key, g => g.Select(x => x.Observed).ToArray());
    }

    internal static async Task<Publication.Revision[]> Revisions(this ResearchDbFactory contexts, long before, CancellationToken token)
    {
        await using var db = contexts.Open();
        // Два клиента могут завершить запись в обратном порядке. Сохраняем все наблюдения, время берём по получению.
        var first = db.Set<PublicationObservationRow>().Where(x => x.Observed < before)
            .GroupBy(x => x.PublicationId).Select(g => new { Id = g.Key, Observed = g.Min(x => x.Observed) });
        var rows = await (from publication in db.Set<PublicationRow>()
                          join observation in first on publication.Id equals observation.Id
                          select new { publication.Id, publication.Body, observation.Observed }).ToArrayAsync(token);
        return rows.Select(x => new Publication.Revision(x.Id, JsonSerializer.Deserialize<Publication>(x.Body, Json)!,
            x.Observed, x.Observed, "Первое наблюдение этой редакции в архиве")).ToArray();
    }
}
