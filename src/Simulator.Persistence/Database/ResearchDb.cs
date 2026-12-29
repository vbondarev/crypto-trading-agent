using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.Database;

internal sealed class ResearchDb(DbContextOptions<ResearchDb> options) : DbContext(options)
{
    // Отдельный трекер для пакетной записи внутри транзакции вызывающего контекста.
    internal ResearchDb CreateWriteContext() => new(options);

    internal const long ResearchJournalLock = -1;
    internal const long MarketJournalLock = -2;

    // Инструменты EF строят модель без подключения к рабочему стенду.
    public ResearchDb() : this((string?)null) { }

    internal ResearchDb(string? connection)
        : this(new DbContextOptionsBuilder<ResearchDb>().UseNpgsql(connection).Options) { }

    public DbSet<StrategyVersionEntity> StrategyVersions { get; set; } = null!;
    public DbSet<StrategyAttemptEntity> StrategyAttempts { get; set; } = null!;
    public DbSet<StrategyEmptyEntity> StrategyEmpty { get; set; } = null!;
    public DbSet<AccountRow> Accounts { get; set; } = null!;
    public DbSet<CandleLease> CandleLeases { get; set; } = null!;
    public DbSet<CandleRow> CandleVersions { get; set; } = null!;
    public DbSet<CoinRow> Coins { get; set; } = null!;
    public DbSet<CoverageScanRow> CoverageScans { get; set; } = null!;
    public DbSet<EventRow> EventVersions { get; set; } = null!;
    public DbSet<PageRow> HistoryPages { get; set; } = null!;
    public DbSet<RangeRow> HistoryRanges { get; set; } = null!;
    public DbSet<InitStateRow> InitState { get; set; } = null!;
    public DbSet<InitValueRow> InitValues { get; set; } = null!;
    public DbSet<InstrumentRow> Instruments { get; set; } = null!;
    public DbSet<InputRow> MarketInputs { get; set; } = null!;
    public DbSet<TechnicalEntity> TechnicalResults { get; set; } = null!;
    public DbSet<ResultRow> MarketResults { get; set; } = null!;
    public DbSet<NewsChannelHistoryRow> NewsChannelHistory { get; set; } = null!;
    public DbSet<NewsChannelRow> NewsChannels { get; set; } = null!;
    public DbSet<NewsDirectoryRow> NewsDirectory { get; set; } = null!;
    public DbSet<NewsEpochRow> NewsEpochs { get; set; } = null!;
    public DbSet<NewsEvidenceRow> NewsEvidence { get; set; } = null!;
    public DbSet<NewsFactRow> NewsFacts { get; set; } = null!;
    public DbSet<NewsIntervalRow> NewsIntervals { get; set; } = null!;
    public DbSet<NewsPublisherRow> NewsPublishers { get; set; } = null!;
    public DbSet<NewsRequestRow> NewsRequests { get; set; } = null!;
    public DbSet<ProjectSourceRow> ProjectSources { get; set; } = null!;
    public DbSet<PublicationObservationRow> PublicationObservations { get; set; } = null!;
    public DbSet<PublicationRow> PublicationVersions { get; set; } = null!;
    public DbSet<ChangeRow> ResearchChanges { get; set; } = null!;
    public DbSet<NewsRow> ResearchNews { get; set; } = null!;
    public DbSet<ParametersRow> ResearchParameters { get; set; } = null!;
    public DbSet<RunRow> ResearchRuns { get; set; } = null!;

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
