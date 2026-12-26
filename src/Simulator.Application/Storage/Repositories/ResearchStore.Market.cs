using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Diagnostics;
using System.Text;
using System.Security.Cryptography;
using Simulator.Application.Storage.CandleHistory;
using Simulator.Application.Storage.Database;
using Simulator.Application.Storage.Entities;

namespace Simulator.Application.Storage.Repositories;

internal sealed partial class ResearchStore
{
    internal async Task<Minute[]> PinHours(string id, string symbol, long edge, Minute[] rows, CancellationToken token = default, CandleMetrics? metrics = null)
    {
        await using var db = Open();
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

    internal async Task<Minute[]?> Hours(string id, string symbol, long edge, CancellationToken token, CandleMetrics? metrics = null)
    {
        await using var db = Open();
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

    private sealed record PageStamp(long Edge, byte[] Digest, int Bytes);

    internal async Task<List<Minute>> Earlier(Contracts.Studies.Research run, string symbol, History history, CancellationToken token)
    {
        if (!history.Cached)
        {
            return await Earlier(run.Id, symbol, token, history.Metrics);
        }

        await using var db = Open();
        var started = Stopwatch.GetTimestamp();
        var stamps = await db.Database.SqlQuery<PageStamp>($"""
            SELECT p.edge_at AS "Edge", sha256(convert_to(p.input_body, 'UTF8')) AS "Digest",
                   octet_length(p.input_body) AS "Bytes"
            FROM market_inputs p JOIN instruments i ON i.id = p.instrument_id
            WHERE p.run_id = {Guid.Parse(run.Id)} AND i.exchange = 'Bybit' AND i.market = 'linear' AND i.symbol = {symbol}
            ORDER BY p.edge_at
            """).ToListAsync(token);
        CandleMetrics.Duration.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            new KeyValuePair<string, object?>("operation", "fingerprints"));
        CandleMetrics.Count("fingerprints", 0);
        var revision = await history.Revision(token);
        var edges = MarketInput.Edges(run.Conditions.Start);
        var end = run.Conditions.Start.ToUnixTimeMilliseconds();
        end -= end % MarketInput.Hour;
        var result = new List<Minute>();
        foreach (var page in stamps)
        {
            var edge = page.Edge;
            var minutes = edge < 0 ? 1 : 60;
            CandleMetrics.Count("fingerprint.bytes", minutes, page.Bytes);
            if (edge >= -edges.Length && edge < end)
            {
                var (from, to) = edge < 0 ? edges[-1 - edge] : (edge, Math.Min(end, edge + 1000 * MarketInput.Hour));
                var rows = await history.Read(symbol, from, to, revision, token,
                    run.Conditions.End.ToUnixTimeMilliseconds(), minutes: minutes).ToArrayAsync(token);
                if (rows.Length > 0 && SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(rows, Json)).SequenceEqual(page.Digest))
                {
                    result.AddRange(rows);
                    continue;
                }
            }

            result.AddRange(await Hours(run.Id, symbol, edge, token, history.Metrics) ?? throw new InvalidDataException());
        }
        return result;
    }

    internal async Task<List<Minute>> Earlier(string id, string symbol, CancellationToken token = default, CandleMetrics? metrics = null)
    {
        await using var db = Open();
        var key = Guid.Parse(id);
        var instruments = InstrumentStore.Query(db, symbol);
        return (await db.Set<InputRow>().Where(x => x.RunId == key && instruments.Any(i => i.Id == x.InstrumentId))
            .OrderBy(x => x.EdgeAt).Select(x => new { x.EdgeAt, x.InputBody }).ToListAsync(token))
            .SelectMany(x => Decode(x.InputBody, x.EdgeAt, metrics)).ToList();
    }
}
