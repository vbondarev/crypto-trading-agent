using Microsoft.EntityFrameworkCore;
using Simulator.Application.Storage.Database;
using Simulator.Application.Studies;
using System.Text.Json;
using Simulator.Application.Storage.News;

namespace Simulator.Application.Storage.Repositories;

internal sealed partial class ResearchStore
{
    private sealed record EvidenceRow(string Id, string Body, long Observed, long Available);

    internal async Task<long[]> NewsDaysAsync(Guid revision, long start, long end, CancellationToken token)
    {
        await using var db = Open();
        return await db.Database.SqlQuery<long>($"""
            SELECT DISTINCT (stamp/86400000)*86400000 AS "Value" FROM (
                SELECT phase_at AS stamp FROM news_evidence WHERE revision={revision}
                UNION ALL SELECT available FROM news_evidence WHERE revision={revision}
                UNION ALL SELECT phase_at FROM news_facts WHERE revision={revision}
                UNION ALL SELECT available FROM news_facts WHERE revision={revision}
                UNION ALL SELECT greatest(from_ms,{start}) FROM news_intervals
                    WHERE revision={revision} AND to_ms>{start} AND from_ms<{end}
            ) d WHERE stamp>={start} AND stamp<{end} ORDER BY 1
            """).ToArrayAsync(token);
    }

    internal async Task<long?> NewsEpochAsync(Guid revision, long selection, CancellationToken token)
    {
        await using var db = Open();
        return await db.Database.SqlQuery<long?>($"""
            SELECT coalesce(e.generation,0) AS "Value" FROM news_channels c
            JOIN news_publishers p ON p.id=c.publisher CROSS JOIN news_directory d
            LEFT JOIN news_epochs e ON e.revision={revision}
            WHERE c.revision={revision} AND d.generation={selection} AND c.enabled AND ((c.automatic AND c.verification='verified') OR c.verification='trial') AND NOT p.reserve
            """).SingleOrDefaultAsync(token);
    }

    private sealed record DaySize(long Epoch, long Bytes);

    private static Task<long> ReadEpochAsync(ResearchDb db, Guid revision, CancellationToken token) =>
        db.Database.SqlQuery<long>($"""
            SELECT generation AS "Value" FROM news_epochs WHERE revision={revision}
            """).SingleOrDefaultAsync(token);

    internal async Task<NewsDay?> ReadDayAsync(Guid revision, long epoch, long day,
        Func<long, bool> tryReserve, Func<CancellationToken, Task> enterDirect, CancellationToken token)
    {
        var end = checked(day + NewsDay.Width);
        const System.Data.IsolationLevel isolation = System.Data.IsolationLevel.RepeatableRead;
        await using (var db = Open())
        await using (var tx = await db.Database.BeginTransactionAsync(isolation, token))
        {
            var size = await EstimateDayAsync(db, revision, day, end, token);
            if (size.Epoch != epoch)
            {
                return null;
            }
            if (tryReserve(size.Bytes))
            {
                var result = await MaterializeDayAsync(db, revision, day, end, token);
                await tx.CommitAsync(token);
                return result;
            }
        }

        // Never queue for the direct reader with a pooled connection or a snapshot held.
        await enterDirect(token);
        await using var direct = Open();
        await using var snapshot = await direct.Database.BeginTransactionAsync(isolation, token);
        if (await ReadEpochAsync(direct, revision, token) != epoch)
        {
            return null;
        }
        var data = await MaterializeDayAsync(direct, revision, day, end, token);
        await snapshot.CommitAsync(token);
        return data;
    }

    private static Task<DaySize> EstimateDayAsync(ResearchDb db, Guid revision, long day, long end, CancellationToken token)
    {
        // Estimate on the same snapshot as the payload. Account for managed strings, JSON buffers,
        // per-row objects and indexes, including all pages and intervals crossing this day.
        return db.Database.SqlQuery<DaySize>($"""
            SELECT coalesce((SELECT generation FROM news_epochs WHERE revision={revision}),0) AS "Epoch",
                (4096 + coalesce((
                    SELECT sum(2048::bigint + 6::bigint * octet_length(p.body))
                    FROM publication_versions p JOIN (
                        SELECT DISTINCT publication_id FROM news_evidence WHERE revision={revision} AND
                        ((phase_at>={day} AND phase_at<{end}) OR (available>={day} AND available<{end}))
                    ) e ON p.id=e.publication_id
                ),0) + coalesce((
                    SELECT sum(1024::bigint + 4::bigint * octet_length(f::text))
                    FROM news_facts f WHERE revision={revision} AND
                        ((phase_at>={day} AND phase_at<{end}) OR (available>={day} AND available<{end}))
                ),0) + coalesce((
                    SELECT sum(512::bigint + 4::bigint * octet_length(i.reason))
                    FROM news_intervals i WHERE revision={revision} AND from_ms<{end} AND to_ms>{day}
                ),0))::bigint AS "Bytes"
            """).SingleAsync(token);
    }

    private static async Task<NewsDay> MaterializeDayAsync(ResearchDb db, Guid revision, long day, long end, CancellationToken token)
    {
        var versions = new List<Publication.Revision>();
        // Restrict the day to first observations. The earlier row can be outside the
        // entire research window, even when the same feed item was downloaded today.
        var rows = db.Database.SqlQuery<EvidenceRow>($"""
            SELECT p.id AS "Id", p.body AS "Body", o.observed AS "Observed", o.available AS "Available"
            FROM news_evidence o JOIN publication_versions p ON o.publication_id=p.id
            WHERE o.revision={revision} AND ((o.phase_at>={day} AND o.phase_at<{end})
                OR (o.available>={day} AND o.available<{end}))
              AND NOT EXISTS (SELECT FROM news_evidence prior WHERE prior.revision=o.revision
                  AND prior.publication_id=o.publication_id AND prior.observed<o.observed)
            ORDER BY p.id
            """).AsAsyncEnumerable();
        await foreach (var row in rows.WithCancellation(token))
        {
            if (Hash(row.Body) != row.Id)
            {
                throw new InvalidDataException();
            }
            versions.Add(new(row.Id, JsonSerializer.Deserialize<Publication>(row.Body, Json)!,
                row.Observed, row.Available, "Первое наблюдение этой редакции в архиве"));
        }
        var claims = await db.Database.SqlQuery<NewsDay.Claim>($"""
            SELECT id AS "Id",publication_id AS "Evidence", author AS "Author",action AS "Action",scope AS "Scope",
                phase AS "Phase",phase_at AS "At",available AS "Available",supersedes AS "Supersedes",withdrawn AS "Withdrawn"
            FROM news_facts f WHERE revision={revision} AND
              ((phase_at>={day} AND phase_at<{end}) OR (available>={day} AND available<{end}))
              AND NOT EXISTS (SELECT FROM news_facts prior WHERE prior.revision=f.revision
                  AND prior.id=f.id AND prior.available<f.available)
            ORDER BY available,id
            """).ToArrayAsync(token);
        var scans = await db.Database.SqlQuery<NewsDay.Scan>($"""
            SELECT from_ms AS "From",to_ms AS "Until",observed AS "Observed",expires AS "Expires",complete AS "Complete",
                reason AS "Reason",pages AS "Pages",items AS "Items"
            FROM news_intervals WHERE revision={revision} AND from_ms<{end} AND to_ms>{day}
            ORDER BY from_ms,to_ms,observed
            """).ToArrayAsync(token);
        return new([.. versions], [.. claims], [.. scans]);
    }

    internal async Task<long?> RecordDayAsync(Guid revision, long selection, NewsDay data, CancellationToken token)
    {
        await using var db = Open();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock_shared(231,1)", token);
        if (await db.Database.SqlQuery<long>($"""
            SELECT generation AS "Value" FROM news_directory WHERE generation={selection}
            """).SingleOrDefaultAsync(token) != selection || !await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM news_channels c JOIN news_publishers p ON c.publisher=p.id
                WHERE c.revision={revision} AND c.enabled AND ((c.automatic AND c.verification='verified') OR c.verification='trial') AND NOT p.reserve) AS "Value"
            """).SingleAsync(token))
        {
            return null;
        }
        if (!data.Versions.IsEmpty)
        {
            // One page per transaction. Keep insertion order stable across concurrent writers.
            var ordered = data.Versions.OrderBy(x => x.Id, StringComparer.Ordinal).ToArray();
            var ids = ordered.Select(x => x.Id).ToArray();
            var bodies = ordered.Select(x => JsonSerializer.Serialize(x.Item, Json)).ToArray();
            var stamps = ordered.Select(x => x.Observed).ToArray();
            var phases = ordered.Select(x => x.Item.Occurred ?? x.Item.Published ?? x.Observed).ToArray();
            for (var i = 0; i < ordered.Length; i++)
            {
                if (Hash(bodies[i]) != ids[i] || ordered[i].Available != stamps[i])
                {
                    throw new InvalidDataException();
                }
            }
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO publication_versions(id,body)
                SELECT id,body FROM unnest({ids},{bodies}) AS v(id,body) ORDER BY id ON CONFLICT DO NOTHING
                """, token);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO publication_observations(publication_id,observed)
                SELECT id,stamp FROM unnest({ids},{stamps}) AS v(id,stamp) ORDER BY id,stamp ON CONFLICT DO NOTHING
                """, token);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO news_evidence(revision,publication_id,observed,available,phase_at)
                SELECT {revision},id,stamp,stamp,phase FROM unnest({ids},{stamps},{phases}) AS v(id,stamp,phase)
                ORDER BY id,stamp ON CONFLICT DO NOTHING
                """, token);
        }
        foreach (var fact in data.Facts.OrderBy(x => x.Id))
        {
            if (!data.Versions.Any(x => x.Id == fact.Evidence && x.Available <= fact.Available))
            {
                throw new InvalidDataException();
            }
            // Earlier observations may commit last. Keep evidence append-only.
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO news_facts(revision,id,publication_id,phase_at,available,author,action,scope,phase,supersedes,withdrawn)
                SELECT {revision},{fact.Id},{fact.Evidence},{fact.At},{fact.Available},{fact.Author},{fact.Action},{fact.Scope},
                    {fact.Phase},{fact.Supersedes},{fact.Withdrawn}
                WHERE NOT EXISTS (SELECT FROM news_facts WHERE revision={revision} AND id={fact.Id} AND available<={fact.Available})
                ON CONFLICT DO NOTHING
                """, token);
        }
        foreach (var scan in data.Coverage)
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO news_intervals(revision,from_ms,to_ms,observed,expires,complete,reason,pages,items)
                VALUES({revision},{scan.From},{scan.Until},{scan.Observed},{scan.Expires},{scan.Complete},
                    {scan.Reason},{scan.Pages},{scan.Items}) ON CONFLICT DO NOTHING
                """, token);
        }
        var epoch = await ReadEpochAsync(db, revision, token);
        await tx.CommitAsync(token);
        return epoch;
    }
}
