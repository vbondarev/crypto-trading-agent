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
        model.Entity<AccountRow>().ToTable("accounts");
        model.Entity<InstrumentRow>().ToTable("instruments");
        model.Entity<RunRow>().ToTable("research_runs");
        model.Entity<ParametersRow>().ToTable("research_parameters");
        model.Entity<ChangeRow>().ToTable("research_changes");
        model.Entity<CandleRow>().ToTable("candle_versions");
        model.Entity<RangeRow>().ToTable("history_ranges");
        model.Entity<PageRow>().ToTable("history_pages");
        model.Entity<InputRow>().ToTable("market_inputs");
        model.Entity<ResultRow>().ToTable("market_results");

        model.Entity<PublicationRow>().ToTable("publication_versions");
        var scans = model.Entity<CoverageScanRow>();
        scans.ToTable("coverage_scans");
        scans.HasKey(x => new { x.Source, x.Completed });
        var observations = model.Entity<PublicationObservationRow>();
        observations.ToTable("publication_observations");
        observations.HasKey(x => new { x.PublicationId, x.Observed });
        observations.HasOne<PublicationRow>().WithMany().HasForeignKey(x => x.PublicationId);
        model.Entity<EventRow>().ToTable("event_versions");
        var sources = model.Entity<ProjectSourceRow>();
        sources.ToTable("project_sources");
        sources.HasKey(x => new { x.Symbol, x.Url });
        var news = model.Entity<NewsRow>();
        news.ToTable("research_news");
        news.HasKey(x => x.RunId);
        news.HasOne<RunRow>().WithMany().HasForeignKey(x => x.RunId);

        var instruments = model.Entity<InstrumentRow>();
        instruments.ToTable(t => t.HasCheckConstraint("instruments_positive_id", "id>0"));
        instruments.HasIndex(x => new { x.Exchange, x.Market, x.Symbol }).IsUnique();
        model.Entity<AccountRow>().HasIndex(x => x.CodexOwnerKey).IsUnique();
        var runs = model.Entity<RunRow>();
        runs.HasOne<AccountRow>().WithMany().HasForeignKey(x => x.AccountId);
        runs.Property(x => x.RunNo).ValueGeneratedOnAdd();
        runs.HasIndex(x => x.RunNo).IsUnique();
        runs.HasIndex(x => new { x.AccountId, x.RequestKey }).IsUnique();
        runs.HasIndex(x => x.AccountId).IsUnique().HasFilter("active");
        runs.Property(x => x.Preparation).HasColumnType("jsonb");
        runs.Property(x => x.MarketCursor).HasColumnType("jsonb");
        runs.Property(x => x.Results).HasColumnType("jsonb");
        runs.ToTable(t =>
        {
            t.HasCheckConstraint("run_state", "active = (status IN ('Preparing','Starting','Analysis','Recovery')) AND active = (finished_at IS NULL) AND (active OR NOT cancelling) AND generation > 0 AND sequence_no >= 0");
            t.HasCheckConstraint("run_status", "status IN ('Preparing','MissingData','Starting','Analysis','Recovery','Completed','Error','Cancelled','Checked','MarketReady')");
        });

        model.Entity<ParametersRow>().HasKey(x => x.RunId);
        model.Entity<ParametersRow>().ToTable(t => t.HasCheckConstraint("valid_parameters",
            "side IN ('LONG','SHORT') AND end_at > start_at AND deposit > 0 AND capital >= deposit AND leverage BETWEEN 1 AND 5 AND reinvest BETWEEN 0 AND 100 AND gain >= 0 AND loss >= 0 AND sensitivity BETWEEN 0 AND 100"));
        model.Entity<ChangeRow>().HasKey(x => x.Version);
        model.Entity<ChangeRow>().Property(x => x.Version).ValueGeneratedNever();
        var leases = model.Entity<CandleLease>();
        leases.ToTable("candle_leases");
        leases.HasOne<InstrumentRow>().WithMany().HasForeignKey(x => x.InstrumentId);
        leases.HasIndex(x => x.ExpiresAt);
        var candles = model.Entity<CandleRow>();
        candles.HasKey(x => x.RevisionId);
        candles.Property(x => x.Minutes).HasDefaultValue(1);
        candles.HasIndex(x => new { x.InstrumentId, x.Minutes, x.OpenedAt, x.RevisionId }).HasDatabaseName("ix_candle_series");
        candles.ToTable(t => t.HasCheckConstraint("valid_candle",
            "minutes IN (1,60) AND opened_at % (minutes * 60000) = 0 AND closed_at = opened_at + minutes * 60000 AND available_at >= closed_at AND low > 0 AND open BETWEEN low AND high AND close BETWEEN low AND high AND volume >= 0"));
        model.Entity<RangeRow>().HasKey(x => new { x.RunId, x.InstrumentId, x.StartAt });
        model.Entity<RangeRow>().ToTable(t => t.HasCheckConstraint("valid_range", "end_at > start_at AND revision_limit >= 0"));
        model.Entity<PageRow>().HasKey(x => new { x.RunId, x.FilterKey, x.CursorKey });
        model.Entity<InputRow>().HasKey(x => new { x.RunId, x.InstrumentId, x.EdgeAt });
        model.Entity<ResultRow>().HasKey(x => x.RunId);
        model.Entity<ResultRow>().ToTable(t => t.HasCheckConstraint("snapshot_time", "(snapshot IS NULL) = (accepted_at IS NULL)"));

        model.Entity<RunRow>().HasOne<InstrumentRow>().WithMany().HasForeignKey(x => x.InstrumentId);
        model.Entity<ParametersRow>().HasOne<RunRow>().WithMany().HasForeignKey(x => x.RunId);
        model.Entity<ChangeRow>().HasOne<RunRow>().WithMany().HasForeignKey(x => x.RunId);
        model.Entity<CandleRow>().HasOne<InstrumentRow>().WithMany().HasForeignKey(x => x.InstrumentId);
        model.Entity<RangeRow>().HasOne<RunRow>().WithMany().HasForeignKey(x => x.RunId);
        model.Entity<RangeRow>().HasOne<InstrumentRow>().WithMany().HasForeignKey(x => x.InstrumentId);
        model.Entity<PageRow>().HasOne<RunRow>().WithMany().HasForeignKey(x => x.RunId);
        model.Entity<InputRow>().HasOne<RunRow>().WithMany().HasForeignKey(x => x.RunId);
        model.Entity<InputRow>().HasOne<InstrumentRow>().WithMany().HasForeignKey(x => x.InstrumentId);
        model.Entity<ResultRow>().HasOne<RunRow>().WithMany().HasForeignKey(x => x.RunId);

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
