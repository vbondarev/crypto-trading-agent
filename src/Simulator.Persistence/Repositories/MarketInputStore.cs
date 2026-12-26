using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Diagnostics;
using System.Text;
using Simulator.Application.Storage.Repositories;
using Simulator.Persistence.Database;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.Repositories;

internal sealed class MarketInputStore(ResearchDbFactory contexts) : IMarketInputs
{
    public async Task<Minute[]> PinHours(string id, string symbol, long edge, Minute[] rows, CancellationToken token = default, CandleMetrics? metrics = null)
    {
        await using var db = contexts.Open();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await db.LockJournal(ResearchDb.ResearchJournalLock, token);
        var key = Guid.Parse(id);
        var instrument = await InstrumentStore.GetOrCreateAsync(db, symbol, token);
        var existing = await db.Set<InputRow>().FindAsync([key, instrument.Id, edge], token);
        if (existing == null)
        {
            db.Add(new InputRow
            {
                RunId = key, InstrumentId = instrument.Id, EdgeAt = edge, InputBody = JsonSerializer.Serialize(rows, Json),
            });
            await db.SaveChangesAsync(token);
        }

        await tx.CommitAsync(token);
        return existing == null ? rows : Decode(existing.InputBody, edge, metrics);
    }

    public async Task<Minute[]?> Hours(string id, string symbol, long edge, CancellationToken token, CandleMetrics? metrics = null)
    {
        await using var db = contexts.Open();
        var key = Guid.Parse(id);
        var instruments = InstrumentStore.Query(db, symbol);
        var body = await db.Set<InputRow>().Where(x => x.RunId == key && x.EdgeAt == edge &&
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
        await using var db = contexts.Open();
        var started = Stopwatch.GetTimestamp();
        var stamps = await db.Database.SqlQuery<MarketPageStamp>($"""
            SELECT p.edge_at AS "Edge", sha256(convert_to(p.input_body, 'UTF8')) AS "Digest",
                   octet_length(p.input_body) AS "Bytes"
            FROM market_inputs p JOIN instruments i ON i.id = p.instrument_id
            WHERE p.run_id = {Guid.Parse(id)} AND i.exchange = 'Bybit' AND i.market = 'linear' AND i.symbol = {symbol}
            ORDER BY p.edge_at
            """).ToListAsync(token);
        CandleMetrics.Duration.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            new KeyValuePair<string, object?>("operation", "fingerprints"));
        CandleMetrics.Count("fingerprints", 0);
        return stamps;
    }

    public async Task<List<Minute>> Earlier(string id, string symbol, CancellationToken token = default, CandleMetrics? metrics = null)
    {
        await using var db = contexts.Open();
        var key = Guid.Parse(id);
        var instruments = InstrumentStore.Query(db, symbol);
        return (await db.Set<InputRow>().Where(x => x.RunId == key && instruments.Any(i => i.Id == x.InstrumentId))
            .OrderBy(x => x.EdgeAt).Select(x => new { x.EdgeAt, x.InputBody }).ToListAsync(token))
            .SelectMany(x => Decode(x.InputBody, x.EdgeAt, metrics)).ToList();
    }
}
