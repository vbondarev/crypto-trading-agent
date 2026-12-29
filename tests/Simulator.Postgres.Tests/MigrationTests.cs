using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;
using Simulator.Persistence.Database;
using Simulator.Persistence.Entities;
using Simulator.Application.Storage.Repositories;
using Simulator.Persistence.Seeding;

namespace Simulator.Postgres.Tests;

public sealed partial class MigrationTests : TestDatabase
{
    private static readonly string[] History = ["20261225190000_Init", "20261229191721_StrategyRegistry"];
    protected override bool InitializeDirectory => false;

    [Fact]
    public async Task SchemaOnlyHasNoInitialRowsIncludingAfterReplay()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            Assert.Equal(History, await db.Database.GetAppliedMigrationsAsync(token));
            var populated = await db.Database.SqlQueryRaw<string>("""
                SELECT 'instruments' FROM instruments UNION ALL SELECT 'coins' FROM coins
                UNION ALL SELECT 'news_publishers' FROM news_publishers
                UNION ALL SELECT 'news_channels' FROM news_channels
                UNION ALL SELECT 'project_sources' FROM project_sources
                UNION ALL SELECT 'news_directory' FROM news_directory
                UNION ALL SELECT 'init_state' FROM init_state
                UNION ALL SELECT 'init_values' FROM init_values
                """).ToListAsync(token);
            Assert.Empty(populated);
            await DatabaseAccess.MigrateAsync(OwnerConnection, token);
        }
    }

    [Theory]
    [InlineData("20261223011740_Init")]
    [InlineData("unknown")]
    public async Task IncompatibleHistoryStopsMigrationAndInitializationBeforeWrites(string incompatible)
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        await db.Database.ExecuteSqlAsync($"""
            UPDATE "__EFMigrationsHistory" SET "MigrationId"={incompatible} WHERE "MigrationId"={History[0]};
            INSERT INTO news_directory(generation) VALUES (19)
            """, token);
        var previous = await db.Database.GetAppliedMigrationsAsync(token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseAccess.MigrateAsync(OwnerConnection, token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => DirectoryInitializer.InitializeAsync(
            db, Fixture.Files(), NullLogger.Instance, token));
        Assert.Equal(previous, await db.Database.GetAppliedMigrationsAsync(token));
        Assert.Empty(await db.Instruments.ToListAsync(token));
        Assert.Equal(19, await db.Database.SqlQueryRaw<long>("""SELECT generation AS "Value" FROM news_directory""").SingleAsync(token));
    }

    [Theory]
    [InlineData("CREATE VIEW leftover AS SELECT 1 AS marker")]
    [InlineData("CREATE SEQUENCE leftover")]
    [InlineData("CREATE FUNCTION leftover() RETURNS integer LANGUAGE sql AS 'SELECT 1'")]
    [InlineData("CREATE TYPE leftover AS ENUM ('marker')")]
    [InlineData("CREATE TABLE leftover(id integer)")]
    public async Task RefusesResidualSchemaBeforeCreatingMigrationHistory(string ddl)
    {
        var token = TestContext.Current.CancellationToken;
        var target = IsolatedConnection();
        await using var db = new ResearchDb(target);
        try
        {
            await db.GetService<IRelationalDatabaseCreator>().CreateAsync(token);
            await db.Database.ExecuteSqlRawAsync(ddl, token);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseAccess.MigrateAsync(target, token));
            Assert.Contains("Несовместимая история", error.Message, StringComparison.Ordinal);
            Assert.True(await db.Database.SqlQueryRaw<bool>("""
                SELECT to_regclass('public."__EFMigrationsHistory"') IS NULL AND to_regclass('public.coins') IS NULL
                    AND (to_regclass('public.leftover') IS NOT NULL OR to_regprocedure('public.leftover()') IS NOT NULL
                         OR to_regtype('public.leftover') IS NOT NULL) AS "Value"
                """).SingleAsync(token));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task MigrationChainSurvivesFailureConcurrentStartAndReplay()
    {
        var token = TestContext.Current.CancellationToken;
        var target = IsolatedConnection();
        await using var db = new ResearchDb(target);
        var migrations = db.Database.GetMigrations().ToArray();
        Assert.Equal(History, migrations);
        var init = migrations[0];
        Assert.EndsWith("_Init", init);
        Assert.False(db.Database.HasPendingModelChanges());
        try
        {
            await db.GetService<IRelationalDatabaseCreator>().CreateAsync(token);
            // Конфликт имени позднего индекса прерывает Init после создания таблиц.
            await db.Database.ExecuteSqlRawAsync("""
                CREATE VIEW ix_candle_series AS SELECT 1 AS id
                """, token);
            await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseAccess.MigrateAsync(target, token));
            // Напрямую проверяем атомарный откат DDL в EF после конфликта позднего индекса.
            var failure = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync(token));
            Assert.Equal(PostgresErrorCodes.DuplicateTable, failure.SqlState);
            Assert.Empty(await db.Database.GetAppliedMigrationsAsync(token));
            await db.Database.ExecuteSqlRawAsync("""
                DROP VIEW ix_candle_series
                """, token);

            await Task.WhenAll(DatabaseAccess.MigrateAsync(target, token), DatabaseAccess.MigrateAsync(target, token));
            Assert.Equal(migrations, await db.Database.GetAppliedMigrationsAsync(token));
            db.Add(new AccountRow { CodexOwnerKey = "fixture", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync(token);
            await DatabaseAccess.MigrateAsync(target, token);
            Assert.Equal(migrations, await db.Database.GetAppliedMigrationsAsync(token));
            Assert.Empty(await db.Database.GetPendingMigrationsAsync(token));
            Assert.Equal("fixture", (await db.Accounts.AsNoTracking().SingleAsync(token)).CodexOwnerKey);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task TestOnlyUpgradePreservesInitData()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        var applied = await db.Database.GetAppliedMigrationsAsync(token);
        var account = new AccountRow { CodexOwnerKey = "before", CreatedAt = DateTime.UtcNow };
        db.Add(account);
        await db.SaveChangesAsync(token);

        // Только этот контекст видит следующую тестовую миграцию в той же базе.
        await using var next = new UpgradeProbe(OwnerConnection);
        await next.Database.MigrateAsync(token);
        var row = await next.Accounts.SingleAsync(token);
        Assert.Equal(account.Id, row.Id);
        Assert.Equal("before", row.CodexOwnerKey);
        var marker = next.Entry(row).Property<int>("UpgradeMarker");
        Assert.Equal(7, marker.CurrentValue);
        marker.CurrentValue = 11;
        await next.SaveChangesAsync(token);
        await next.Database.MigrateAsync(token);
        await next.Entry(row).ReloadAsync(token);
        Assert.Equal(11, marker.CurrentValue);
        Assert.Equal("before", row.CodexOwnerKey);
        Assert.Equal(applied.Append(UpgradeProbeMigration.Id), await db.Database.GetAppliedMigrationsAsync(token));
    }

    [Fact]
    public async Task ReplayKeepsMinuteVersionsAndSeparatesHours()
    {
        var token = TestContext.Current.CancellationToken;
        var target = IsolatedConnection();
        await using var db = new ResearchDb(target);
        try
        {
            await db.Database.MigrateAsync(db.Database.GetMigrations().First(), token);
            await db.Database.ExecuteSqlRawAsync("""
                WITH instrument AS (
                    INSERT INTO instruments(exchange,market,symbol) VALUES ('Bybit','linear','ATOMUSDT') RETURNING id
                )
                INSERT INTO candle_versions (instrument_id,opened_at,closed_at,available_at,open,high,low,close,volume,source)
                SELECT id,0,60000,60000,1,2,1,2,v,'old' FROM instrument CROSS JOIN (VALUES (5),(6)) AS versions(v) ORDER BY v
                """, token);
            await DatabaseAccess.MigrateAsync(target, token);
            await DatabaseAccess.MigrateAsync(target, token);
            await using var clean = new ResearchDb(OwnerConnection);
            Assert.Equal(await Schema(clean, token), await Schema(db, token));
            Assert.Equal(db.Database.GetMigrations(), await db.Database.GetAppliedMigrationsAsync(token));
            var rows = await db.CandleVersions.OrderBy(x => x.RevisionId).ToArrayAsync(token);
            Assert.Equal(new long[] { 1, 2 }, rows.Select(x => x.RevisionId));
            Assert.Equal(new decimal?[] { 5, 6 }, rows.Select(x => x.Volume));
            Assert.All(rows, x => Assert.Equal(1, x.Minutes));
            var instrument = await InstrumentStore.Query(db, "ATOMUSDT").SingleAsync(token);
            Assert.True(instrument.Id > 0);
            Assert.All(rows, x => Assert.Equal(instrument.Id, x.InstrumentId));
            var hour = new CandleRow { InstrumentId = instrument.Id, Minutes = 60, ClosedAt = 3600000,
                AvailableAt = 3600000, Open = 1, High = 2, Low = 1, Close = 1, Source = MarketInput.HourSource };
            db.Add(hour);
            await db.SaveChangesAsync(token);
            Assert.Single(await db.CandleVersions.Where(x => x.Minutes == 60).ToListAsync(token));
            foreach (var sql in new[] { "INSERT INTO candle_versions SELECT * FROM candle_versions LIMIT 1",
                "UPDATE candle_versions SET minutes=2, closed_at=120000 WHERE minutes=60" })
            {
                var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(sql, token));
                Assert.True(error.SqlState is PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.CheckViolation);
            }
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }

    private static Task<List<string>> Schema(ResearchDb db, CancellationToken token) =>
        db.Database.SqlQueryRaw<string>("""
            SELECT concat_ws('/',table_name,column_name,data_type,is_nullable,column_default)
            FROM information_schema.columns WHERE table_schema='public'
            UNION ALL SELECT indexdef FROM pg_indexes WHERE schemaname='public'
            UNION ALL SELECT conrelid::regclass::text || pg_get_constraintdef(oid)
            FROM pg_constraint WHERE connamespace='public'::regnamespace ORDER BY 1
            """).ToListAsync(token);

    [Fact]
    public async Task ApplicationCannotChangeSchemaOrRecordsOfMigrations()
    {
        await using var db = new ResearchDb(Connection);
        foreach (var command in new[] { "CREATE TABLE unauthorized(i int)", "DELETE FROM accounts", "INSERT INTO init_state VALUES (1,true)",
            "SELECT * FROM init_values", "SELECT * FROM news_channel_history", "UPDATE coins SET name='forbidden'",
            "CREATE ROLE unauthorized", "SELECT * FROM \"__EFMigrationsHistory\"", "DELETE FROM \"__EFMigrationsHistory\"",
            "UPDATE candle_versions SET volume = 0" })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(command, TestContext.Current.CancellationToken));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        }

        Assert.Equal(33, db.Model.GetEntityTypes().Count());
    }
}
