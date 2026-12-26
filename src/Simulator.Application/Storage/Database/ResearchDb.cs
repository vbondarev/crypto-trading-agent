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

    internal async Task CheckHistoryAsync(CancellationToken token, bool allowEmpty = false)
    {
        var applied = (await Database.GetAppliedMigrationsAsync(token)).ToArray();
        var known = Database.GetMigrations().ToArray();
        // Только мигратор может начать с пустой базы. Повтор требует точного совпадения истории.
        if (applied.Length == 0 && allowEmpty)
        {
            var exists = await Database.SqlQueryRaw<bool>("""
                SELECT (EXISTS (
                    SELECT FROM pg_catalog.pg_class
                    WHERE relnamespace='public'::regnamespace AND relkind NOT IN ('i','I')
                        AND NOT (relkind='r' AND relname='__EFMigrationsHistory'))
                    OR EXISTS (SELECT FROM pg_catalog.pg_proc WHERE pronamespace='public'::regnamespace)
                    OR EXISTS (SELECT FROM pg_catalog.pg_type WHERE typnamespace='public'::regnamespace
                        AND typtype IN ('d','e','r','m'))) AS "Value"
                """).SingleAsync(token);
            if (!exists)
            {
                return;
            }
        }
        else if (applied.Length > 0 && applied.SequenceEqual(known))
        {
            return;
        }

        throw new InvalidOperationException("Несовместимая история миграций. Проверьте версию схемы и целевую БД.");
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDbFunction(typeof(ResearchDb).GetMethod(nameof(TryLock))!).HasName("pg_try_advisory_xact_lock").IsBuiltIn();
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

    // EF переводит вызов в функцию PostgreSQL. Блокировка живёт до конца транзакции.
    public static bool TryLock(long id) => throw new NotSupportedException();

    internal async Task LockJournal(long id, CancellationToken token)
    {
        if (Database.CurrentTransaction == null)
        {
            throw new InvalidOperationException("Нужна транзакция для записи журнала.");
        }

        // Проекция одной строки без изменения ключей, на которые ссылаются свечи.
        var anchor = Instruments("BTCUSDT");
        var delay = 2;
        while (!await anchor.Select(i => TryLock(id)).SingleAsync(token))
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

            row = Instrument(symbol);
            Add(row);
            await SaveChangesAsync(token);
        }

        return row;
    }
}
