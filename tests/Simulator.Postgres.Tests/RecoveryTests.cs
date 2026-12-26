using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Simulator.Contracts.Studies;
using Xunit;
using Simulator.Application.Storage.CandleHistory;
using Simulator.Persistence.Database;
using Simulator.Persistence.Entities;

namespace Simulator.Postgres.Tests;

public sealed class RecoveryTests : TestDatabase
{
    [Fact]
    public async Task LostConnectionAtCommitAllowsIdempotentRecovery()
    {
        var token = TestContext.Current.CancellationToken;
        var settings = new NpgsqlConnectionStringBuilder(Connection) { Pooling = false };
        var store = new TestStores(settings.ConnectionString);
        var form = new Conditions("BTCUSDT", "LONG", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddMinutes(1),
            50, 500, 5, 50, 10, 10, 20);
        var body = JsonSerializer.SerializeToElement(form);
        await using var db = new ResearchDb(OwnerConnection);
        // Обрывается исключительно текущее подключение к одноразовой базе этого теста.
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION interrupt_commit() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN PERFORM pg_terminate_backend(pg_backend_pid()); RETURN NEW; END; $$;
            CREATE CONSTRAINT TRIGGER interrupt_commit AFTER INSERT ON research_changes
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION interrupt_commit();
            """, token);
        await Assert.ThrowsAnyAsync<NpgsqlException>(() =>
            store.Research.Create("key", body, form, _ => Task.FromResult("v"), owner: "fixture", token: token));
        Assert.Empty(await store.Research.ActiveRuns(token));
        Assert.Equal(0, await store.Research.LatestVersion(token));
        await db.Database.ExecuteSqlRawAsync("DROP FUNCTION interrupt_commit() CASCADE", token);
        var result = await store.Research.Create("key", body, form, _ => Task.FromResult("v"), owner: "fixture", token: token);
        Assert.Equal(result.Run!.Id, Assert.Single(await store.Research.Changes(0, "fixture", token)).Id);
    }

    [Fact]
    public async Task LateWriterCannotPassAnUncommittedCandle()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new TestStores(Connection);
        var history = new PostgresHistory(store.Contexts);
        var first = new Minute("BTCUSDT", 0, 60000, 61000, 1, 2, 1, 1, 0, ResearchContract.Source);
        await history.Import([JsonSerializer.Serialize(first)], token);
        await using var db = store.Contexts.Open();
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await db.LockJournal(-2, token);
        var row = await db.Set<CandleRow>().AsNoTracking().SingleAsync(token);
        row.RevisionId = 0;
        row.Volume = 2;
        row.AvailableAt = 62000;
        db.Add(row);
        await db.SaveChangesAsync(token);

        var later = history.Import([JsonSerializer.Serialize(first with { Available = 63000, Volume = 3 })], token);
        var original = await history.Revision(token);
        Assert.False(later.IsCompleted);
        await tx.CommitAsync(token);
        await later;
        var latest = await history.Revision(token);
        Assert.True(original < row.RevisionId && row.RevisionId < latest);
        Assert.Equal(first, await history.Read(first.Symbol, 0, 60000, original, token).SingleAsync(token));
        Assert.Equal(2, (await history.Read(first.Symbol, 0, 60000, latest, token, 63000).SingleAsync(token)).Volume);
        Assert.Equal(3, (await history.Read(first.Symbol, 0, 60000, latest, token).SingleAsync(token)).Volume);
    }

    [Fact]
    public async Task DiskFailureRollsBackBothStateAndJournal()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new TestStores(Connection);
        var form = new Conditions("BTCUSDT", "LONG", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddMinutes(1),
            50, 500, 5, 50, 10, 10, 20);
        var original = (await store.Research.Create("first", JsonSerializer.SerializeToElement(form), form,
            _ => Task.FromResult("v"), owner: "fixture", token: token)).Run!;
        await using var db = new ResearchDb(OwnerConnection);
        await FailWritesAsync(db, token);
        var history = new PostgresHistory(store.Contexts);
        var line = JsonSerializer.Serialize(new Minute("BTCUSDT", 0, 60000, 61000, 1, 2, 1, 1, 0, ResearchContract.Source));
        var failed = await Assert.ThrowsAsync<DbUpdateException>(() => history.Import([line], token));
        Assert.Equal(PostgresErrorCodes.DiskFull, Assert.IsType<PostgresException>(failed.InnerException).SqlState);
        Assert.Equal(0, await history.Revision(token));
        var change = original with { Sequence = 1 };
        var error = await Assert.ThrowsAsync<PostgresException>(() => store.Research.Change(original, change, token));
        Assert.Equal(PostgresErrorCodes.DiskFull, error.SqlState);
        Assert.Equal(original.Version, await store.Research.LatestVersion(token));
        Assert.Equal(0, (await store.Research.Read(original.Id, token))!.Sequence);
        await db.Database.ExecuteSqlRawAsync("DROP FUNCTION fail_write() CASCADE", token);
        await history.Import([line], token);
        Assert.Equal(1, (await store.Research.Change(original, change, token))!.Sequence);
        Assert.Single(await store.Research.Changes(original.Version, "fixture", token));
    }
}
