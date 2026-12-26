using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Simulator.Persistence.Database;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.CandleHistory;

internal sealed partial class PostgresHistory
{
    internal override async Task<long?> Pinned(string id, string symbol, long from, long to, CancellationToken token = default)
    {
        await using var db = contexts.Open();
        return await Ranges(db, id, symbol).Where(r => r.StartAt <= from && r.EndAt >= to)
            .Select(r => (long?)r.RevisionLimit).SingleOrDefaultAsync(token);
    }

    private static IQueryable<RangeRow> Ranges(ResearchDb db, string id, string symbol)
    {
        var run = Guid.Parse(id);
        var instruments = InstrumentStore.Query(db, symbol);
        return db.Set<RangeRow>().Where(r => r.RunId == run && instruments.Any(i => i.Id == r.InstrumentId));
    }

    private static async Task CheckSession(ResearchDb db, string id, Research expected, CancellationToken token)
    {
        await db.LockJournal(ResearchDb.ResearchJournalLock, token);
        var key = Guid.Parse(id);
        if (expected.Id != id || expected.Session == null || !await db.Set<RunRow>().AnyAsync(r =>
            r.Id == key && r.Active && !r.Cancelling && r.ContextRead &&
            r.Generation == expected.Generation && r.CoordinatorSessionId == expected.Session, token))
        {
            throw new InvalidDataException("Сессия исследования больше не активна.");
        }
    }

    internal override async Task Pin(string id, string symbol, long from, long to, long revision, string digest, CancellationToken token, Contracts.Studies.Research expected)
    {
        await using var db = contexts.Open();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await CheckSession(db, id, expected, token);
        db.Add(new RangeRow
        {
            RunId = Guid.Parse(id), InstrumentId = (await InstrumentStore.Query(db, symbol).SingleAsync(token)).Id, StartAt = from,
            EndAt = to, RevisionLimit = revision, Digest = digest,
        });
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
    }

    internal override async Task<List<(long From, long To, long? Revision)>> Parts(string id, string symbol, long from, long to, CancellationToken token = default)
    {
        var segments = new List<(long From, long To, long? Revision)>();
        await using var db = contexts.Open();
        var ranges = Ranges(db, id, symbol).Where(r => r.EndAt > from && r.StartAt < to).OrderBy(r => r.StartAt);
        await foreach (var range in ranges.AsAsyncEnumerable().WithCancellation(token))
        {
            var start = Math.Max(from, range.StartAt);
            if (from < start)
            {
                segments.Add((from, start, null));
            }

            from = Math.Min(to, range.EndAt);
            segments.Add((start, from, range.RevisionLimit));
        }

        if (from < to)
        {
            segments.Add((from, to, null));
        }

        return segments;
    }

    internal override async Task<string?> Page(string run, string filter, string? cursor, bool previous = false, CancellationToken token = default)
    {
        await using var db = contexts.Open();
        if (!Guid.TryParseExact(run, "N", out var id))
        {
            return null;
        }

        var key = cursor ?? string.Empty;
        return await db.Set<PageRow>().Where(p => p.RunId == id && p.FilterKey == filter &&
            (previous ? p.NextCursor == key : p.CursorKey == key)).Select(p => p.ResponseBody).FirstOrDefaultAsync(token);
    }

    internal override async Task RecordPage(string run, string filter, string? cursor, string text, Research expected, CancellationToken token)
    {
        await using var db = contexts.Open();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await CheckSession(db, run, expected, token);
        using var doc = JsonDocument.Parse(text);
        db.Add(new PageRow
        {
            RunId = Guid.Parse(run), FilterKey = filter, CursorKey = cursor ?? string.Empty, ResponseBody = text,
            NextCursor = doc.RootElement.TryGetProperty("next", out var next) ? next.GetString() : null, IssuedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
    }
}
