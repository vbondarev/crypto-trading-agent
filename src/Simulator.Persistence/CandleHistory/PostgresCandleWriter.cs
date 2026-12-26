using Simulator.Persistence.Database;

namespace Simulator.Persistence.CandleHistory;

internal sealed class PostgresCandleWriter(ResearchDb db, ICandleCache? cache = null) : ICandleWriter
{
    public async Task SaveBars(Minute[] bars, CancellationToken token)
    {
        using var write = db.BeginWrite();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await db.LockJournal(ResearchDb.MarketJournalLock, token);
        var ids = new Dictionary<string, long>();
        foreach (var symbol in bars.Select(b => b.Symbol).Distinct())
        {
            ids[symbol] = (await InstrumentStore.GetOrCreateAsync(db, symbol, token)).Id;
        }

        foreach (var bar in bars)
        {
            db.Add(CandleRows.FromMinute(ids[bar.Symbol], bar, 1));
        }

        var blocks = bars.DistinctBy(x => (x.Symbol, x.Opened / BlockKey.Width(1)))
            .Select(x => (x.Symbol, x.Opened));
        await CandleRows.CommitAsync(db, tx, cache, 1, blocks, token);
    }
}
