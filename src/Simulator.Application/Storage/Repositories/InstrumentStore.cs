using Microsoft.EntityFrameworkCore;
using Simulator.Application.Storage.Database;
using Simulator.Application.Storage.Entities;

namespace Simulator.Application.Storage.Repositories;

internal static class InstrumentStore
{
    private const string Exchange = "Bybit";
    private const string Market = "linear";

    internal static IQueryable<InstrumentRow> Query(ResearchDb db, string symbol) =>
        db.Set<InstrumentRow>().Where(i => i.Exchange == Exchange && i.Market == Market && i.Symbol == symbol);

    internal static async Task<InstrumentRow> GetOrCreateAsync(ResearchDb db, string symbol, CancellationToken token)
    {
        var row = await Query(db, symbol).SingleOrDefaultAsync(token);
        if (row != null)
        {
            return row;
        }

        if (symbol is "BTCUSDT" or "ETHUSDT")
        {
            throw new InvalidOperationException("Отсутствует начальный инструмент. Требуется отдельная инициализация.");
        }

        await db.LockJournal(ResearchDb.MarketJournalLock, token);
        row = await Query(db, symbol).SingleOrDefaultAsync(token);
        if (row != null)
        {
            return row;
        }

        if (!await DatabaseAccess.DirectoryReadyAsync(db, token))
        {
            throw new InvalidOperationException("Справочник инструментов не инициализирован.");
        }

        row = new InstrumentRow { Symbol = symbol, Exchange = Exchange, Market = Market };
        db.Add(row);
        // Сохраняем изменения в транзакции вызывающего кода, чтобы получить ID инструмента.
        await db.SaveChangesAsync(token);
        return row;
    }
}
