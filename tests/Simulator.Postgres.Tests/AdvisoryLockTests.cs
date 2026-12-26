using Microsoft.EntityFrameworkCore;
using Simulator.Persistence.Database;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed class AdvisoryLockTests : TestDatabase
{
    [Fact]
    public async Task MigrationAndInitializationExcludeEachOtherOnOriginalSchemaKey()
    {
        var token = TestContext.Current.CancellationToken;
        await using var first = new ResearchDb(OwnerConnection);
        await using var second = new ResearchDb(OwnerConnection);
        Task<bool> Available() => second.Database.SqlQueryRaw<bool>("""
            SELECT pg_try_advisory_xact_lock(219, 1) AS "Value"
            """).SingleAsync(token);

        await first.Database.OpenConnectionAsync(token);
        await AdvisoryLocks.LockMigrationAsync(first, token);
        try
        {
            Assert.False(await Available());
        }
        finally
        {
            await AdvisoryLocks.UnlockMigrationAsync(first);
        }
        Assert.True(await Available());
        await using var tx = await first.Database.BeginTransactionAsync(token);
        await AdvisoryLocks.LockInitializationAsync(first, token);
        Assert.False(await Available());
        await tx.RollbackAsync(token);
        Assert.True(await Available());
    }

    [Fact]
    public async Task SeedExcludesReadersButSharedDirectoryLocksCoexist()
    {
        var token = TestContext.Current.CancellationToken;
        await using var first = new ResearchDb(OwnerConnection);
        await using var second = new ResearchDb(Connection);
        Task<bool> CanRead() => second.Database.SqlQueryRaw<bool>("""
            SELECT pg_try_advisory_xact_lock_shared(231, 1) AS "Value"
            """).SingleAsync(token);
        Task<bool> CanWrite() => second.Database.SqlQueryRaw<bool>("""
            SELECT pg_try_advisory_xact_lock(231, 1) AS "Value"
            """).SingleAsync(token);

        await using (var seed = await first.Database.BeginTransactionAsync(token))
        {
            await AdvisoryLocks.LockDirectoryForSeedAsync(first, token);
            Assert.False(await CanRead());
            await seed.RollbackAsync(token);
        }
        await using var read = await first.Database.BeginTransactionAsync(token);
        await AdvisoryLocks.LockDirectorySharedAsync(first, token);
        Assert.True(await CanRead());
        Assert.False(await CanWrite());
        await read.CommitAsync(token);
        Assert.True(await CanWrite());
    }

    [Fact]
    public async Task PhysicalDisconnectReleasesCollectionLock()
    {
        var token = TestContext.Current.CancellationToken;
        var id = Guid.NewGuid();
        await using var contender = new ResearchDb(Connection);
        Task<bool> Available() => contender.Database.SqlQuery<bool>($"""
            SELECT pg_try_advisory_xact_lock(233, hashtext({id}::text)) AS "Value"
            """).SingleAsync(token);
        var settings = new Npgsql.NpgsqlConnectionStringBuilder(Connection) { Pooling = false };
        await using (var holder = new ResearchDb(settings.ConnectionString))
        {
            await holder.Database.OpenConnectionAsync(token);
            Assert.True(await AdvisoryLocks.TryLockCollectionAsync(holder, id));
            Assert.False(await Available());
        }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        while (!await Available())
        {
            await Task.Delay(20, limit.Token);
        }
    }

    [Fact]
    public async Task CollectionSurvivesRollbackAndReleasesOriginalRunKey()
    {
        var token = TestContext.Current.CancellationToken;
        var id = Guid.NewGuid();
        await using var first = new ResearchDb(Connection);
        await using var second = new ResearchDb(Connection);
        await first.Database.OpenConnectionAsync(token);
        Task<bool> Available() => second.Database.SqlQuery<bool>($"""
            SELECT pg_try_advisory_xact_lock(233, hashtext({id}::text)) AS "Value"
            """).SingleAsync(token);

        await using var tx = await first.Database.BeginTransactionAsync(token);
        Assert.True(await AdvisoryLocks.TryLockCollectionAsync(first, id));
        try
        {
            await tx.RollbackAsync(token);
            Assert.False(await Available());
        }
        finally
        {
            await AdvisoryLocks.UnlockCollectionAsync(first, id);
        }
        Assert.True(await Available());
    }
}
