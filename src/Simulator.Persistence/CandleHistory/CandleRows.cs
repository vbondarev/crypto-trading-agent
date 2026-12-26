using Microsoft.EntityFrameworkCore.Storage;
using Simulator.Persistence.Database;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.CandleHistory;

internal static class CandleRows
{
    internal static Minute ToMinute(CandleRow row, string symbol) =>
        new(symbol, row.OpenedAt, row.ClosedAt, row.AvailableAt, row.Open, row.High, row.Low, row.Close, row.Volume, row.Source);

    internal static CandleRow FromMinute(long instrument, Minute bar, int minutes) => new()
    {
        InstrumentId = instrument, Minutes = minutes, OpenedAt = bar.Opened, ClosedAt = bar.Closed,
        AvailableAt = bar.Available, Open = bar.Open ?? throw new InvalidDataException(),
        High = bar.High ?? throw new InvalidDataException(), Low = bar.Low ?? throw new InvalidDataException(),
        Close = bar.Close ?? throw new InvalidDataException(), Volume = bar.Volume, Source = bar.Source,
    };

    // Вызывающий код держит блокировку журнала до фиксации. Кэш меняется только после неё.
    internal static async Task CommitAsync(ResearchDb db, IDbContextTransaction transaction, ICandleCache? cache,
        int minutes, IEnumerable<(string Symbol, long Opened)> blocks, CancellationToken token)
    {
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        if (cache != null)
        {
            foreach (var (symbol, opened) in blocks)
            {
                cache.Invalidate(symbol, minutes, opened);
            }
        }
    }
}
