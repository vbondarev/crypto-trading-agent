using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;

namespace Simulator.Persistence.Database;

internal sealed class ResearchDb(DbContextOptions<ResearchDb> options) : DbContext(options)
{
    internal const long ResearchJournalLock = -1;
    internal const long MarketJournalLock = -2;

    // Инструменты EF строят модель без подключения к рабочему стенду.
    public ResearchDb() : this((string?)null) { }

    internal ResearchDb(string? connection)
        : this(new DbContextOptionsBuilder<ResearchDb>().UseNpgsql(connection).Options) { }

    // Одна операция записи владеет отслеживаемыми сущностями даже при откате или отмене.
    internal WriteSession BeginWrite() => new(this);

    internal readonly struct WriteSession : IDisposable
    {
        private readonly ResearchDb db;

        internal WriteSession(ResearchDb db)
        {
            this.db = db;
            if (db.ChangeTracker.HasChanges())
            {
                throw new InvalidOperationException("The context contains pending changes.");
            }
            db.ChangeTracker.Clear();
        }

        public void Dispose() => db.ChangeTracker.Clear();
    }

    // В Init нет индексов по project_sources.channel_id и news_evidence.publication_id.
    // Индексы внешних ключей перечислены явно в конфигурациях таблиц.
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.Conventions.Remove(typeof(ForeignKeyIndexConvention));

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
