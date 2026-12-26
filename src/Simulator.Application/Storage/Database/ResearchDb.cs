using System.Text.Json;
using Microsoft.EntityFrameworkCore;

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
}
