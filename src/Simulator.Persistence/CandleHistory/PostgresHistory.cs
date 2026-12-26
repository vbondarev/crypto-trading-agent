using Microsoft.EntityFrameworkCore;
using Simulator.Persistence.Database;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.CandleHistory;

internal sealed partial class PostgresHistory(ResearchDbFactory contexts, ICandleCache? cache = null) : History
{
    internal override async Task SaveBars(Minute[] bars, CancellationToken token)
    {
        await using var db = contexts.Open();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await db.LockJournal(ResearchDb.MarketJournalLock, token);
        var ids = new Dictionary<string, long>();
        foreach (var symbol in bars.Select(b => b.Symbol).Distinct())
        {
            ids[symbol] = (await InstrumentStore.GetOrCreateAsync(db, symbol, token)).Id;
        }

        foreach (var bar in bars)
        {
            db.Add(Row(ids[bar.Symbol], bar, 1));
        }

        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        foreach (var bar in bars.DistinctBy(x => (x.Symbol, x.Opened / BlockKey.Width(1))))
        {
            cache?.Invalidate(bar.Symbol, 1, bar.Opened);
        }
    }

    private static CandleRow Row(long instrument, Minute bar, int minutes) => new()
    {
        InstrumentId = instrument, Minutes = minutes, OpenedAt = bar.Opened, ClosedAt = bar.Closed,
        AvailableAt = bar.Available, Open = bar.Open ?? throw new InvalidDataException(),
        High = bar.High ?? throw new InvalidDataException(), Low = bar.Low ?? throw new InvalidDataException(),
        Close = bar.Close ?? throw new InvalidDataException(), Volume = bar.Volume, Source = bar.Source,
    };

    internal override async Task<long> Revision(CancellationToken token = default)
    {
        await using var db = contexts.Open();
        return await db.Set<CandleRow>().MaxAsync(c => (long?)c.RevisionId, token) ?? 0;
    }
}
