using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Simulator.Application.Storage;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed class MigrationTests : TestDatabase
{
    [Fact]
    public async Task MigrationChainSurvivesFailureConcurrentStartAndReplay()
    {
        var token = TestContext.Current.CancellationToken;
        var target = IsolatedConnection();
        await using var db = new ResearchDb(target);
        var migrations = db.Database.GetMigrations().ToArray();
        Assert.Equal(2, migrations.Length);
        var init = migrations[0];
        Assert.EndsWith("_Init", init);
        Assert.False(db.Database.HasPendingModelChanges());
        try
        {
            await db.GetService<IRelationalDatabaseCreator>().CreateAsync(token);
            // Конфликт имени позднего индекса прерывает Init после создания таблиц.
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE "IX_candle_versions_instrument_id_opened_at_revision_id" (id int)
                """, token);
            var failure = await Assert.ThrowsAsync<PostgresException>(() => DatabaseAccess.MigrateAsync(target, token));
            Assert.Equal(PostgresErrorCodes.DuplicateTable, failure.SqlState);
            Assert.Empty(await db.Database.GetAppliedMigrationsAsync(token));
            await db.Database.ExecuteSqlRawAsync("""
                DROP TABLE "IX_candle_versions_instrument_id_opened_at_revision_id"
                """, token);

            await Task.WhenAll(DatabaseAccess.MigrateAsync(target, token), DatabaseAccess.MigrateAsync(target, token));
            Assert.Equal(migrations, await db.Database.GetAppliedMigrationsAsync(token));
            db.Add(new AccountRow { CodexOwnerKey = "fixture", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync(token);
            await DatabaseAccess.MigrateAsync(target, token);
            Assert.Equal(migrations, await db.Database.GetAppliedMigrationsAsync(token));
            Assert.Empty(await db.Database.GetPendingMigrationsAsync(token));
            Assert.Equal("fixture", (await db.Set<AccountRow>().AsNoTracking().SingleAsync(token)).CodexOwnerKey);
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
        var row = await next.Set<AccountRow>().SingleAsync(token);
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
    public async Task UpgradeKeepsMinuteVersionsAndSeparatesHours()
    {
        var token = TestContext.Current.CancellationToken;
        var target = IsolatedConnection();
        await using var db = new ResearchDb(target);
        try
        {
            await db.Database.MigrateAsync(db.Database.GetMigrations().First(), token);
            db.Add(ResearchDb.Instrument("ATOMUSDT", 42));
            await db.SaveChangesAsync(token);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO candle_versions (instrument_id,opened_at,closed_at,available_at,open,high,low,close,volume,source)
                VALUES (42,0,60000,60000,1,2,1,2,5,'old'),(42,0,60000,60000,1,2,1,2,6,'old')
                """, token);
            await DatabaseAccess.MigrateAsync(target, token);
            await DatabaseAccess.MigrateAsync(target, token);
            await using var clean = new ResearchDb(OwnerConnection);
            Assert.Equal(await Schema(clean, token), await Schema(db, token));
            Assert.Equal(db.Database.GetMigrations(), await db.Database.GetAppliedMigrationsAsync(token));
            var rows = await db.Set<CandleRow>().OrderBy(x => x.RevisionId).ToArrayAsync(token);
            Assert.Equal(new long[] { 1, 2 }, rows.Select(x => x.RevisionId));
            Assert.Equal(new decimal?[] { 5, 6 }, rows.Select(x => x.Volume));
            Assert.All(rows, x => Assert.Equal(1, x.Minutes));
            var hour = new CandleRow { InstrumentId = 42, Minutes = 60, ClosedAt = 3600000,
                AvailableAt = 3600000, Open = 1, High = 2, Low = 1, Close = 1, Source = MarketInput.HourSource };
            db.Add(hour);
            await db.SaveChangesAsync(token);
            Assert.Single(await db.Set<CandleRow>().Where(x => x.Minutes == 60).ToListAsync(token));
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
        foreach (var command in new[] { "CREATE TABLE unauthorized(i int)", "DELETE FROM accounts",
            "CREATE ROLE unauthorized", "SELECT * FROM \"__EFMigrationsHistory\"", "UPDATE candle_versions SET volume = 0" })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(command, TestContext.Current.CancellationToken));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        }

        Assert.Equal(11, db.Model.GetEntityTypes().Count());
    }
}
