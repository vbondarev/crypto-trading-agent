using System.Text;
using Simulator.Application.Storage.Repositories;
using Microsoft.EntityFrameworkCore;
using Simulator.Persistence.Entities;
using Simulator.Persistence.Database;
using Simulator.Application.Studies;
using System.Text.Json;
using Simulator.Application.Storage.News;

namespace Simulator.Persistence.Repositories;

internal sealed class PublicNewsStore(ResearchDb db) : INewsStorage
{
    private sealed record EvidenceRow(string Id, string Body, long Observed, long Available);

    public async Task<long[]> NewsDaysAsync(Guid revision, long start, long end, CancellationToken token)
    {
        var evidence = db.NewsEvidence.Where(e => e.Revision == revision);
        var facts = db.NewsFacts.Where(f => f.Revision == revision);
        var intervals = db.NewsIntervals.Where(i => i.Revision == revision && i.ToMs > start && i.FromMs < end);

        return await evidence.Select(e => e.PhaseAt)
            .Concat(evidence.Select(e => e.Available))
            .Concat(facts.Select(f => f.PhaseAt))
            .Concat(facts.Select(f => f.Available))
            .Concat(intervals.Select(i => Math.Max(i.FromMs, start)))
            .Where(stamp => stamp >= start && stamp < end)
            .Select(stamp => stamp / NewsDay.Width * NewsDay.Width)
            .Distinct()
            .OrderBy(day => day)
            .ToArrayAsync(token);
    }

    private IQueryable<NewsChannelRow> EligibleChannels(Guid revision) =>
        db.NewsChannels
            .Where(c => c.Revision == revision && c.Enabled &&
                (c.Verification == "trial" || c.Automatic && c.Verification == "verified"))
            .Join(db.NewsPublishers.Where(p => !p.Reserve), c => c.Publisher, p => p.Id, (c, _) => c);

    public Task<long?> NewsEpochAsync(Guid revision, long selection, CancellationToken token) =>
        EligibleChannels(revision)
            .SelectMany(c => db.NewsDirectory.Where(d => d.Generation == selection), (c, _) => c)
            .LeftJoin(db.NewsEpochs, c => c.Revision, e => e.Revision,
                (_, epoch) => epoch == null ? (long?)0 : epoch.Generation)
            .SingleOrDefaultAsync(token);

    private sealed record DaySize(long Epoch, long Bytes);

    public async Task<NewsDay?> ReadDayAsync(Guid revision, long epoch, long day,
        Func<long, bool> tryReserve, Func<CancellationToken, Task> enterDirect, CancellationToken token)
    {
        var end = checked(day + NewsDay.Width);
        const System.Data.IsolationLevel isolation = System.Data.IsolationLevel.RepeatableRead;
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
        await using var snapshot = await db.Database.BeginTransactionAsync(isolation, token);
        if (await DatabaseAccess.ReadNewsEpochAsync(db, revision, token) != epoch)
        {
            return null;
        }
        var data = await MaterializeDayAsync(db, revision, day, end, token);
        await snapshot.CommitAsync(token);
        return data;
    }

    private enum Part { Epoch, Publication, Fact, Interval }

    private static async Task<DaySize> EstimateDayAsync(ResearchDb db, Guid revision, long day, long end, CancellationToken token)
    {
        // Отдельные ветки UNION ALL не перемножают строки. EXISTS учитывает публикацию
        // один раз по id, даже если за день она наблюдалась несколько раз.
        var evidence = db.NewsEvidence.AsNoTracking().Where(e => e.Revision == revision &&
            ((e.PhaseAt >= day && e.PhaseAt < end) || (e.Available >= day && e.Available < end)));
        var publications = db.PublicationVersions.AsNoTracking().Where(p => evidence.Any(e => e.PublicationId == p.Id));
        var facts = db.NewsFacts.AsNoTracking().Where(f => f.Revision == revision &&
            ((f.PhaseAt >= day && f.PhaseAt < end) || (f.Available >= day && f.Available < end)));
        var intervals = db.NewsIntervals.AsNoTracking().Where(i => i.Revision == revision && i.FromMs < end && i.ToMs > day);
        var parts = await db.NewsEpochs.AsNoTracking().Where(e => e.Revision == revision)
            .Select(e => new { Kind = Part.Epoch, Bytes = e.Generation })
            .Concat(publications.Select(p => new { Kind = Part.Publication, Bytes = (long)p.BodyBytes }))
            .Concat(facts.Select(f => new { Kind = Part.Fact, Bytes = (long)f.FactBytes }))
            .Concat(intervals.Select(i => new { Kind = Part.Interval, Bytes = (long)i.ReasonBytes }))
            .GroupBy(row => row.Kind)
            .Select(g => new { Kind = g.Key, Count = g.LongCount(), Total = g.Sum(row => row.Bytes) })
            .ToListAsync(token);

        long epoch = 0, bytes = 4096;
        checked
        {
            foreach (var part in parts)
            {
                if (part.Kind == Part.Epoch)
                {
                    epoch = part.Total;
                    continue;
                }
                bytes += part.Kind switch
                {
                    Part.Publication => 2048 * part.Count + 6 * part.Total,
                    Part.Fact => 1024 * part.Count + 4 * part.Total,
                    Part.Interval => 512 * part.Count + 4 * part.Total,
                    _ => throw new InvalidDataException("Unknown news size component"),
                };
            }
        }
        return new(epoch, bytes);
    }

    private static async Task<NewsDay> MaterializeDayAsync(ResearchDb db, Guid revision, long day, long end, CancellationToken token)
    {
        var versions = new List<Publication.Revision>();
        // Restrict the day to first observations. The earlier row can be outside the
        // entire research window, even when the same feed item was downloaded today.
        var evidence = db.NewsEvidence;
        var rows = evidence.Where(o => o.Revision == revision &&
                ((o.PhaseAt >= day && o.PhaseAt < end) || (o.Available >= day && o.Available < end)) &&
                !evidence.Any(prior => prior.Revision == o.Revision &&
                    prior.PublicationId == o.PublicationId && prior.Observed < o.Observed))
            .Join(db.PublicationVersions, o => o.PublicationId, p => p.Id, (o, p) => new { Observation = o, Publication = p })
            .OrderBy(x => x.Publication.Id)
            .Select(x => new EvidenceRow(x.Publication.Id, x.Publication.Body, x.Observation.Observed, x.Observation.Available));
        await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(token))
        {
            if (Hash(row.Body) != row.Id)
            {
                throw new InvalidDataException();
            }
            versions.Add(new(row.Id, JsonSerializer.Deserialize<Publication>(row.Body, Json)!,
                row.Observed, row.Available, "Первое наблюдение этой редакции в архиве"));
        }
        var facts = db.NewsFacts;
        var claims = await facts.Where(f => f.Revision == revision &&
                ((f.PhaseAt >= day && f.PhaseAt < end) || (f.Available >= day && f.Available < end)) &&
                !facts.Any(prior => prior.Revision == f.Revision && prior.Id == f.Id && prior.Available < f.Available))
            .OrderBy(f => f.Available).ThenBy(f => f.Id)
            .Select(f => new NewsDay.Claim(f.Id, f.PublicationId, f.Author, f.Action, f.Scope, f.Phase,
                f.PhaseAt, f.Available, f.Supersedes, f.Withdrawn))
            .ToArrayAsync(token);
        var scans = await db.NewsIntervals
            .Where(i => i.Revision == revision && i.FromMs < end && i.ToMs > day)
            .OrderBy(i => i.FromMs).ThenBy(i => i.ToMs).ThenBy(i => i.Observed)
            .Select(i => new NewsDay.Scan(i.FromMs, i.ToMs, i.Observed, i.Expires, i.Complete, i.Reason, i.Pages, i.Items))
            .ToArrayAsync(token);
        return new([.. versions], [.. claims], [.. scans]);
    }

    public async Task<long?> RecordDayAsync(Guid revision, long selection, NewsDay data, CancellationToken token)
    {
        await using var tx = await db.Database.BeginTransactionAsync(token);
        var epoch = await RecordInTransactionAsync(revision, selection, data, token);
        if (epoch.HasValue)
        {
            token.ThrowIfCancellationRequested();
            await tx.CommitAsync(token);
        }
        return epoch;
    }

    // Подготовка синтетического архива использует ту же запись в своей транзакции.
    internal async Task<long?> RecordInTransactionAsync(Guid revision, long selection, NewsDay data, CancellationToken token)
    {
        if (db.Database.CurrentTransaction == null)
        {
            throw new InvalidOperationException("News recording requires a transaction");
        }
        using var write = db.BeginWrite();
        await AdvisoryLocks.LockDirectorySharedAsync(db, token);
        if (await db.NewsDirectory.Where(d => d.Generation == selection)
            .Select(d => d.Generation).SingleOrDefaultAsync(token) != selection ||
            !await EligibleChannels(revision).AnyAsync(token))
        {
            return null;
        }
        await DatabaseAccess.RequireNewsWriterAsync(db, token);
        await AdvisoryLocks.LockNewsEpochAsync(db, revision, shared: false, token);
        var before = await DatabaseAccess.FindNewsEpochAsync(db, revision, token);
        long inserted = 0;
        if (!data.Versions.IsEmpty)
        {
            // One page per transaction. Keep insertion order stable across concurrent writers.
            var ordered = data.Versions.OrderBy(x => x.Id, StringComparer.Ordinal).ToArray();
            var ids = ordered.Select(x => x.Id).ToArray();
            var bodies = ordered.Select(x => JsonSerializer.Serialize(x.Item, Json)).ToArray();
            var sizes = bodies.Select(body => Encoding.UTF8.GetByteCount(body)).ToArray();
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
                INSERT INTO publication_versions(id,body,body_bytes)
                SELECT id,body,size FROM unnest({ids},{bodies},{sizes}) AS v(id,body,size) ORDER BY id ON CONFLICT DO NOTHING
                """, token);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO publication_observations(publication_id,observed)
                SELECT id,stamp FROM unnest({ids},{stamps}) AS v(id,stamp) ORDER BY id,stamp ON CONFLICT DO NOTHING
                """, token);
            inserted += await db.Database.ExecuteSqlAsync($"""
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
            inserted += await db.Database.ExecuteSqlAsync($"""
                INSERT INTO news_facts(revision,id,publication_id,phase_at,available,author,action,scope,phase,supersedes,withdrawn,fact_bytes)
                SELECT {revision},{fact.Id},{fact.Evidence},{fact.At},{fact.Available},{fact.Author},{fact.Action},{fact.Scope},
                    {fact.Phase},{fact.Supersedes},{fact.Withdrawn},{NewsFactSize.Bytes(fact)}
                WHERE NOT EXISTS (SELECT FROM news_facts WHERE revision={revision} AND id={fact.Id} AND available<={fact.Available})
                ON CONFLICT DO NOTHING
                """, token);
        }
        inserted += await InsertIntervalsAsync(revision, data, token);
        var expected = checked((before ?? 0) + inserted);
        if (inserted > 0)
        {
            if (before is null)
            {
                db.NewsEpochs.Add(new() { Revision = revision, Generation = expected });
                if (await db.SaveChangesAsync(token) != 1)
                {
                    throw new InvalidDataException("Unexpected news epoch insert count");
                }
            }
            else if (await db.NewsEpochs.Where(e => e.Revision == revision && e.Generation == before.Value)
                .ExecuteUpdateAsync(set => set.SetProperty(e => e.Generation, expected), token) != 1)
            {
                throw new InvalidDataException("Unexpected news epoch update count");
            }
        }

        var actual = await DatabaseAccess.FindNewsEpochAsync(db, revision, token);
        if (actual != (inserted > 0 ? expected : before))
        {
            throw new InvalidDataException("Unexpected news epoch after write");
        }
        return expected;
    }

    private async Task<long> InsertIntervalsAsync(Guid revision, NewsDay data, CancellationToken token)
    {
        const int rowLimit = 256;
        const int reasonLimit = 1024 * 1024;
        long inserted = 0;
        var scans = data.Coverage;
        for (var start = 0; start < scans.Length;)
        {
            token.ThrowIfCancellationRequested();
            var count = 1;
            var bytes = Encoding.UTF8.GetByteCount(scans[start].Reason);
            while (count < rowLimit && start + count < scans.Length)
            {
                var next = Encoding.UTF8.GetByteCount(scans[start + count].Reason);
                if (next > reasonLimit - bytes)
                {
                    break;
                }
                bytes += next;
                count++;
            }

            // Проверка CHECK обязательна даже для дублей. Фильтрация перед AddRange
            // пропускает её, а обычная вставка EF не игнорирует конфликт ключа.
            if (count == 1)
            {
                var scan = scans[start];
                inserted += await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO news_intervals(revision,from_ms,to_ms,observed,expires,complete,reason,pages,items,reason_bytes)
                    VALUES({revision},{scan.From},{scan.Until},{scan.Observed},{scan.Expires},{scan.Complete},
                        {scan.Reason},{scan.Pages},{scan.Items},{bytes}) ON CONFLICT DO NOTHING
                    """, token);
            }
            else
            {
                var starts = new long[count];
                var ends = new long[count];
                var observed = new long[count];
                var expires = new long[count];
                var complete = new bool[count];
                var reasons = new string[count];
                var pages = new int[count];
                var items = new int[count];
                var sizes = new int[count];
                for (var i = 0; i < count; i++)
                {
                    var scan = scans[start + i];
                    starts[i] = scan.From;
                    ends[i] = scan.Until;
                    observed[i] = scan.Observed;
                    expires[i] = scan.Expires;
                    complete[i] = scan.Complete;
                    reasons[i] = scan.Reason;
                    pages[i] = scan.Pages;
                    items[i] = scan.Items;
                    sizes[i] = Encoding.UTF8.GetByteCount(scan.Reason);
                }
                inserted += await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO news_intervals(revision,from_ms,to_ms,observed,expires,complete,reason,pages,items,reason_bytes)
                    SELECT {revision},lo,hi,stamp,expiry,done,why,p,i,size
                    FROM unnest({starts},{ends},{observed},{expires},{complete},{reasons},{pages},{items},{sizes})
                        WITH ORDINALITY AS v(lo,hi,stamp,expiry,done,why,p,i,size,ordinal)
                    ORDER BY ordinal ON CONFLICT DO NOTHING
                    """, token);
            }
            start += count;
        }
        return inserted;
    }
}
