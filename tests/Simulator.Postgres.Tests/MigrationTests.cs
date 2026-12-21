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
    public async Task OnlyInitSurvivesFailureConcurrentStartAndReplay()
    {
        var token = TestContext.Current.CancellationToken;
        var target = IsolatedConnection();
        await using var db = new ResearchDb(target);
        var init = Assert.Single(db.Database.GetMigrations());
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
            Assert.Equal(init, Assert.Single(await db.Database.GetAppliedMigrationsAsync(token)));
            db.Add(new AccountRow { CodexOwnerKey = "fixture", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync(token);
            await DatabaseAccess.MigrateAsync(target, token);
            Assert.Equal(init, Assert.Single(await db.Database.GetAppliedMigrationsAsync(token)));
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
        var init = Assert.Single(await db.Database.GetAppliedMigrationsAsync(token));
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
        Assert.Equal(new[] { init, UpgradeProbeMigration.Id }, await db.Database.GetAppliedMigrationsAsync(token));
    }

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

        Assert.Equal(10, db.Model.GetEntityTypes().Count());
    }
}
