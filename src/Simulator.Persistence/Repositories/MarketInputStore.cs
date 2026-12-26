using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Diagnostics;
using System.Text;
using System.Security.Cryptography;
using Simulator.Application.Storage.Repositories;
using Simulator.Persistence.Database;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.Repositories;

internal sealed class MarketInputStore(ResearchDb db) : IMarketInputs
{
    public async Task<Minute[]> PinHours(string id, string symbol, long edge, Minute[] rows, CancellationToken token = default, CandleMetrics? metrics = null)
    {
        using var write = db.BeginWrite();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await db.LockJournal(ResearchDb.ResearchJournalLock, token);
        var key = Guid.Parse(id);
        var instrument = await InstrumentStore.GetOrCreateAsync(db, symbol, token);
        var existing = await db.MarketInputs.FindAsync([key, instrument.Id, edge], token);
        if (existing == null)
        {
            var body = JsonSerializer.Serialize(rows, Json);
            var bytes = Encoding.UTF8.GetBytes(body);
            db.MarketInputs.Add(new InputRow
            {
                RunId = key, InstrumentId = instrument.Id, EdgeAt = edge, InputBody = body,
                InputBytes = bytes.Length, InputDigest = SHA256.HashData(bytes),
            });
            await db.SaveChangesAsync(token);
        }

        await tx.CommitAsync(token);
        return existing == null ? rows : Decode(existing.InputBody, edge, metrics);
    }

    public async Task<Minute[]?> Hours(string id, string symbol, long edge, CancellationToken token, CandleMetrics? metrics = null)
    {
        var key = Guid.Parse(id);
        var instruments = InstrumentStore.Query(db, symbol);
        var body = await db.MarketInputs.Where(x => x.RunId == key && x.EdgeAt == edge &&
            instruments.Any(i => i.Id == x.InstrumentId)).Select(x => x.InputBody).SingleOrDefaultAsync(token);
        return body == null ? null : Decode(body, edge, metrics);
    }

    private static Minute[] Decode(string body, long edge, CandleMetrics? metrics)
    {
        var rows = JsonSerializer.Deserialize<Minute[]>(body, Json)!;
        metrics?.Snapshot(edge, rows.Length, Encoding.UTF8.GetByteCount(body));
        return rows;
    }

    public async Task<List<MarketPageStamp>> Fingerprints(string id, string symbol, CancellationToken token)
    {
        var started = Stopwatch.GetTimestamp();
        var key = Guid.Parse(id);
        var stamps = await db.MarketInputs.AsNoTracking().Where(p => p.RunId == key)
            .Join(InstrumentStore.Query(db, symbol), p => p.InstrumentId, i => i.Id, (p, i) => p)
            .OrderBy(p => p.EdgeAt)
            .Select(p => new MarketPageStamp(p.EdgeAt, p.InputDigest, p.InputBytes))
            .ToListAsync(token);
        CandleMetrics.Duration.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            new KeyValuePair<string, object?>("operation", "fingerprints"));
        CandleMetrics.Count("fingerprints", 0);
        return stamps;
    }

    public async Task<List<Minute>> Earlier(string id, string symbol, CancellationToken token = default, CandleMetrics? metrics = null)
    {
        var key = Guid.Parse(id);
        var instruments = InstrumentStore.Query(db, symbol);
        return (await db.MarketInputs.Where(x => x.RunId == key && instruments.Any(i => i.Id == x.InstrumentId))
            .OrderBy(x => x.EdgeAt).Select(x => new { x.EdgeAt, x.InputBody }).ToListAsync(token))
            .SelectMany(x => Decode(x.InputBody, x.EdgeAt, metrics)).ToList();
    }
}
