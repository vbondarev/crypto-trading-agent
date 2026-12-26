using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Simulator.Application.Storage.Entities;

namespace Simulator.Application.Storage.Database;

internal sealed class ResearchDb(string? connection) : DbContext
{
    internal const long ResearchJournalLock = -1;
    internal const long MarketJournalLock = -2;

    // Инструменты EF строят модель без подключения к рабочему стенду.
    public ResearchDb() : this(null) { }

    protected override void OnConfiguring(DbContextOptionsBuilder options) => options.UseNpgsql(connection);

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.ApplyConfigurationsFromAssembly(typeof(ResearchDb).Assembly);

        foreach (var entity in model.Model.GetEntityTypes())
        {
            foreach (var property in entity.GetProperties())
            {
                property.SetColumnName(JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name));
            }
        }
    }

    internal static InstrumentRow Instrument(string symbol) =>
        new() { Symbol = symbol, Exchange = "Bybit", Market = "linear" };

    internal IQueryable<InstrumentRow> Instruments(string symbol) =>
        Set<InstrumentRow>().Where(i => i.Exchange == "Bybit" && i.Market == "linear" && i.Symbol == symbol);

    internal async Task LockJournal(long id, CancellationToken token)
    {
        if (Database.CurrentTransaction == null)
        {
            throw new InvalidOperationException("Нужна транзакция для записи журнала.");
        }

        // Блокировка действует до завершения текущей транзакции.
        var acquired = Database.SqlQuery<bool>($"""
            SELECT pg_try_advisory_xact_lock({id}) AS "Value"
            """);
        var delay = 2;
        while (!await acquired.SingleAsync(token))
        {
            await Task.Delay(delay, token);
            delay = Math.Min(50, delay * 2);
        }
    }

    internal async Task<InstrumentRow> Resolve(string symbol, CancellationToken token = default)
    {
        var row = await Instruments(symbol).SingleOrDefaultAsync(token);
        if (row == null)
        {
            if (symbol is "BTCUSDT" or "ETHUSDT")
            {
                throw new InvalidOperationException("Отсутствует начальный инструмент. Требуется отдельная инициализация.");
            }

            await LockJournal(MarketJournalLock, token);
            row = await Instruments(symbol).SingleOrDefaultAsync(token);
            if (row != null)
            {
                return row;
            }

            if (!await DatabaseAccess.DirectoryReadyAsync(this, token))
            {
                throw new InvalidOperationException("Справочник инструментов не инициализирован.");
            }

            row = Instrument(symbol);
            Add(row);
            await SaveChangesAsync(token);
        }

        return row;
    }
}
