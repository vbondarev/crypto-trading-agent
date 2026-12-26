using Microsoft.EntityFrameworkCore;
using Simulator.Persistence.Database;
using Simulator.Persistence.Entities;
using Simulator.Application.Storage.Repositories;

namespace Simulator.Persistence.CandleHistory;

internal sealed class PostgresPageReservations(ResearchDb db, CandleMetrics metrics,
    ICandleCache? cache = null) : IPageReservations
{
    private static Task<DateTime> Clock(ResearchDb db, CancellationToken token) =>
        db.Database.SqlQueryRaw<DateTime>("""SELECT clock_timestamp() AS "Value" """).SingleAsync(token);

    private async Task<List<Minute>> Coverage(ResearchDb db, long instrument, string symbol,
        int minutes, long from, long to, DateTime now, CancellationToken token)
    {
        var rows = await db.Set<CandleRow>().AsNoTracking()
            .Where(x => x.InstrumentId == instrument && x.Minutes == minutes && x.OpenedAt >= from && x.OpenedAt < to)
            .GroupBy(x => x.OpenedAt).Select(g => g.OrderByDescending(x => x.RevisionId).First())
            .ToListAsync(token);
        metrics.Rows(minutes, rows.Count);
        var stamp = new DateTimeOffset(now).ToUnixTimeMilliseconds();
        return rows.OrderBy(x => x.OpenedAt)
            .Select(x => CandleRows.ToMinute(x, symbol))
            .Where(x => MarketInput.Check(x, symbol, stamp, minutes) == null).ToList();
    }

    // В одной транзакции выбираем свободную часть страницы. Сеть не держит блокировку.
    public async Task<(PageReservation? Lease, List<Minute> Bars, bool Busy)> Reserve(
        string symbol, int minutes, long from, long to, HashSet<long> attempted, CancellationToken token)
    {
        using var write = db.BeginWrite();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await db.LockJournal(ResearchDb.MarketJournalLock, token);
        var instrument = (await InstrumentStore.GetOrCreateAsync(db, symbol, token)).Id;
        var now = await Clock(db, token);
        var leases = db.Set<CandleLease>();
        await leases.Where(x => x.ExpiresAt <= now).ExecuteDeleteAsync(token);
        var held = await leases.Where(x => x.InstrumentId == instrument && x.Minutes == minutes &&
            x.StartAt < to && x.EndAt > from).ToListAsync(token);
        var bars = await Coverage(db, instrument, symbol, minutes, from, to, now, token);
        var present = bars.Select(x => x.Opened).ToHashSet();
        CandleLease? lease = null;
        var busy = false;
        var step = minutes * 60000L;
        for (var at = from; at < to; at += step)
        {
            var blocked = held.Any(x => x.StartAt <= at && at < x.EndAt);
            if (blocked || present.Contains(at) || attempted.Contains(at))
            {
                if (lease != null)
                {
                    break;
                }
                busy |= blocked && !present.Contains(at) && !attempted.Contains(at);
                continue;
            }

            lease ??= new CandleLease { Id = Guid.NewGuid(), InstrumentId = instrument, Minutes = minutes,
                StartAt = at, ExpiresAt = now.AddSeconds(90) };
            lease.EndAt = at + step;
        }

        if (lease != null)
        {
            db.Add(lease);
            await db.SaveChangesAsync(token);
        }
        await tx.CommitAsync(token);
        return (lease == null ? null : new PageReservation(lease.Id, lease.InstrumentId, lease.Minutes,
            lease.StartAt, lease.EndAt), bars, busy);
    }

    public async Task<HashSet<long>?> Publish(string symbol, PageReservation lease, List<Minute> bars, CancellationToken token)
    {
        using var write = db.BeginWrite();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await db.LockJournal(ResearchDb.MarketJournalLock, token);
        var now = await Clock(db, token);
        if (await db.Set<CandleLease>().Where(x => x.Id == lease.Id && x.ExpiresAt > now).ExecuteDeleteAsync(token) != 1)
        {
            return null;
        }

        var present = (await Coverage(db, lease.InstrumentId, symbol, lease.Minutes, lease.StartAt, lease.EndAt, now, token))
            .Select(x => x.Opened).ToHashSet();
        var stamp = new DateTimeOffset(now).ToUnixTimeMilliseconds();
        foreach (var bar in bars)
        {
            if (bar.Opened >= lease.StartAt && bar.Opened < lease.EndAt &&
                MarketInput.Check(bar, symbol, stamp, lease.Minutes) == null && present.Add(bar.Opened))
            {
                db.Add(CandleRows.FromMinute(lease.InstrumentId, bar, lease.Minutes));
            }
        }
        await CandleRows.CommitAsync(db, tx, cache, lease.Minutes,
            present.Count == 0 ? [] : Blocks(symbol, lease), token);
        return present;
    }

    private static IEnumerable<(string Symbol, long Opened)> Blocks(string symbol, PageReservation lease)
    {
        var width = BlockKey.Width(lease.Minutes);
        for (var at = lease.StartAt / width * width; at < lease.EndAt; at += width)
        {
            yield return (symbol, at);
        }
    }

    public async Task Release(Guid id, CancellationToken token)
    {
        await db.Set<CandleLease>().Where(x => x.Id == id).ExecuteDeleteAsync(token);
    }
}
