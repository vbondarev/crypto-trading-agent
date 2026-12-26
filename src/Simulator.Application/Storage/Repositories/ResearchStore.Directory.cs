using Microsoft.EntityFrameworkCore;
using Simulator.Application.Storage.News;

namespace Simulator.Application.Storage.Repositories;

internal sealed partial class ResearchStore
{
    internal async Task<bool> DirectoryReadyAsync(CancellationToken token)
    {
        await using var db = Open();
        return await db.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS (SELECT FROM init_state WHERE id=1 AND ready) AS "Value"
            """).SingleAsync(token);
    }

    internal async Task<NewsSelection> SelectNewsAsync(string symbol, CancellationToken token,
        Guid? runId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);
        await using var db = Open();
        await using var read = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, token);
        var version = await db.Database.SqlQueryRaw<DirectoryVersion>("""
            SELECT storage_id AS "Storage", generation AS "Generation" FROM news_directory
            """).SingleAsync(token);
        var asset = await db.Database.SqlQuery<string>($"""
            SELECT 'coin:'||b.id AS "Value" FROM instruments i JOIN coins b ON b.instrument_id=i.id
            WHERE i.symbol={symbol} AND i.exchange='Bybit' AND i.market='linear'
              AND ({runId}::uuid IS NULL OR EXISTS (
                  SELECT FROM research_runs r WHERE r.id={runId}::uuid AND r.instrument_id=i.id))
            """).SingleOrDefaultAsync(token);
        var channels = await db.Database.SqlQuery<NewsChannel>($"""
            WITH links AS (
                SELECT * FROM project_sources WHERE symbol={symbol} AND status='verified' AND btrim(proof)<>''
                    AND asset={asset}::text
            )
            SELECT c.id AS "Id", p.id AS "Publisher", p.name AS "Name", p.category AS "Category",
                (c.verification='trial') AS "Trial", c.limitations AS "Limitations",
                p.purpose AS "Purpose", p.competence AS "Competence", c.topic AS "Topic", c.format AS "Format", c.url AS "Url",
                c.parameters::text AS "Parameters", c.revision AS "Revision",
                coalesce(e.generation,0) AS "Epoch", l.asset AS "Asset", coalesce(l.proof,c.proof) AS "Proof"
            FROM news_channels c JOIN news_publishers p ON p.id=c.publisher
            LEFT JOIN news_epochs e ON e.revision=c.revision
            LEFT JOIN links l ON p.category='project' AND l.channel_id=c.id AND l.url=c.url AND l.format=c.format
                AND lower(l.host)=lower(split_part(c.url,'/',3))
            WHERE c.enabled AND ((c.automatic AND c.verification='verified') OR c.verification='trial') AND NOT p.reserve
                AND p.purpose IS NOT NULL AND c.format<>'unknown'
                AND (p.category<>'project' OR l.asset IS NOT NULL)
            ORDER BY c.id
            """).ToArrayAsync(token);
        var reasons = await db.Database.SqlQueryRaw<Exclusion>("""
            SELECT c.id AS "Id", CASE
                WHEN NOT c.enabled THEN 'Выключен'
                WHEN p.reserve THEN 'Резерв'
                WHEN c.format='unknown' THEN 'Нет адаптера'
                WHEN NOT c.automatic AND c.verification<>'trial' THEN 'Нет допуска'
                WHEN p.category='project' THEN 'Нет однозначной связи с активом'
                ELSE 'Не прошёл проверку параметров' END AS "Reason"
            FROM news_channels c JOIN news_publishers p ON p.id=c.publisher ORDER BY c.id
            """).ToArrayAsync(token);
        await read.CommitAsync(token);
        var restricted = channels.Where(x => Uri.TryCreate(x.Url, UriKind.Absolute, out var address)
            && NewsChannel.Restricted(address.IdnHost)).Select(x => x.Id).ToHashSet();
        var accepted = channels.Where(channel => channel.Permitted()).DistinctBy(x => x.Id).ToArray();
        return new(version.Storage, version.Generation, accepted)
        {
            Exclusions = reasons.Where(x => !accepted.Any(y => y.Id == x.Id))
                .ToDictionary(x => x.Id, x => restricted.Contains(x.Id) ? "Ограничения издателя" : x.Reason),
        };
    }

    private sealed record Exclusion(string Id, string Reason);
    private sealed record DirectoryVersion(Guid Storage, long Generation);
}
