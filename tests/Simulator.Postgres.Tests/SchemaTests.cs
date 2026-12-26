using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;
using Simulator.Application.Storage.Database;
using Simulator.Application.Storage.Entities;
using Simulator.Application.Storage.Repositories;
using Simulator.Application.Storage.Seeding;

namespace Simulator.Postgres.Tests;

public sealed class SchemaTests : TestDatabase
{
    protected override bool WithoutEther => true;
    protected override bool InitializeDirectory => false;

    // Проверяем результат миграций, включая произвольный SQL и новые таблицы вне модели EF.
    private static Task CheckEmptyAsync(ResearchDb db, CancellationToken token) =>
        db.Database.ExecuteSqlRawAsync("""
            DO $guard$
            DECLARE relation regclass; populated boolean;
            BEGIN
                FOR relation IN
                    SELECT oid::regclass FROM pg_class
                    WHERE relnamespace='public'::regnamespace AND relkind IN ('r','p')
                        AND relname <> '__EFMigrationsHistory'
                LOOP
                    EXECUTE format('SELECT EXISTS (SELECT FROM %s)', relation) INTO populated;
                    IF populated THEN RAISE EXCEPTION 'Unexpected data in %', relation; END IF;
                END LOOP;
            END $guard$;
            """, token);

    [Fact]
    public async Task ModelSchemaReadinessAndFirstAccessDoNotSeedData()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        var model = db.GetService<IDesignTimeModel>().Model;
        Assert.Empty(model.GetEntityTypes().SelectMany(entity => entity.GetSeedData()));
        await CheckEmptyAsync(db, token);

        var store = new ResearchStore(Connection);
        Assert.False(await store.DirectoryReadyAsync(token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SelectNewsAsync("ETHUSDT", token));
        await using var app = new ResearchDb(Connection);
        await using (var transaction = await app.Database.BeginTransactionAsync(token))
        {
            foreach (var symbol in new[] { "BTCUSDT", "ETHUSDT", "SOLUSDT" })
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => InstrumentStore.GetOrCreateAsync(app, symbol, token));
            }
            await transaction.CommitAsync(token);
        }
        await CheckEmptyAsync(db, token);

        await DirectoryInitializer.InitializeAsync(db, Fixture.Files(), NullLogger.Instance, token);
        Assert.True(await store.DirectoryReadyAsync(token));
        await db.Database.ExecuteSqlRawAsync("DELETE FROM instruments WHERE (exchange,market,symbol)=('Bybit','linear','ETHUSDT')", token);
        await using var write = await app.Database.BeginTransactionAsync(token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => InstrumentStore.GetOrCreateAsync(app, "ETHUSDT", token));
        Assert.Empty(await InstrumentStore.Query(app, "ETHUSDT").ToListAsync(token));
        Assert.Equal("SOLUSDT", (await InstrumentStore.GetOrCreateAsync(app, "SOLUSDT", token)).Symbol);
        await write.CommitAsync(token);
    }

    [Fact]
    public async Task JournalLockWorksBeforeSeedAndReleasesOnRollback()
    {
        var token = TestContext.Current.CancellationToken;
        await using var holder = new ResearchDb(Connection);
        await using var contender = new ResearchDb(Connection);
        await using var holding = await holder.Database.BeginTransactionAsync(token);
        await using var waiting = await contender.Database.BeginTransactionAsync(token);
        var key = ResearchDb.MarketJournalLock;
        var tryLock = contender.Database.SqlQuery<bool>($"""
            SELECT pg_try_advisory_xact_lock({key}) AS "Value"
            """);

        await holder.LockJournal(key, token);
        Assert.False(await tryLock.SingleAsync(token));

        await holding.RollbackAsync(token);
        Assert.True(await tryLock.SingleAsync(token));
        Assert.Empty(await contender.Set<InstrumentRow>().ToListAsync(token));
    }

    [Fact]
    public async Task AdditionalCoinsSurviveInitialLoadAndReplay()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        var store = new ResearchStore(Connection);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO coins(symbol,name)
            VALUES ('EXT1','Outside one'),
                   ('EXT2','Outside two')
            """, token);
        Assert.False(await store.DirectoryReadyAsync(token));
        for (var pass = 0; pass < 2; pass++)
        {
            await DirectoryInitializer.InitializeAsync(db, Fixture.Files(), NullLogger.Instance, token);
            Assert.True(await store.DirectoryReadyAsync(token));
            Assert.True(await db.Database.SqlQueryRaw<bool>("""
                SELECT count(*)=102 AND count(*) FILTER (WHERE id BETWEEN 1 AND 100)=100
                    AND count(*) FILTER (WHERE (id,symbol,name) IN (
                        (101,'EXT1','Outside one'),
                        (102,'EXT2','Outside two')))=2 AS "Value"
                FROM coins
                """).SingleAsync(token));
        }
    }

    [Fact]
    public async Task ChannelHistoryKeepsExactVersionsBeforeReplacementAndRemoval()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO news_publishers(id,name,category,purpose) VALUES ('probe','Probe','project','primary');
            INSERT INTO news_channels(id,publisher,format,url,topic,verification,checked_at,proof,automatic)
            VALUES ('history-probe','probe','rss','https://example.org/old','test','verified',
                '2026-01-01T00:00:00Z','original proof',true)
            """, token);
        const string current = """SELECT to_jsonb(c)::text AS "Value" FROM news_channels c WHERE id='history-probe'""";
        var original = await db.Database.SqlQueryRaw<string>(current).SingleAsync(token);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE news_channels SET url='https://example.org/new' WHERE id='history-probe'
            """, token);
        var replaced = await db.Database.SqlQueryRaw<string>(current).SingleAsync(token);
        Assert.NotEqual(original, replaced);
        await db.Database.ExecuteSqlRawAsync("DELETE FROM news_channels WHERE id='history-probe'", token);
        var versions = await db.Database.SqlQueryRaw<string>("""
            SELECT (to_jsonb(h)-'archived_at')::text FROM news_channel_history h WHERE id='history-probe'
            """).ToListAsync(token);
        Assert.Equal(2, versions.Count);
        Assert.Contains(original, versions);
        Assert.Contains(replaced, versions);
        await using var app = new ResearchDb(Connection);
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            app.Database.ExecuteSqlRawAsync("DELETE FROM news_channel_history", token));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    [Fact]
    public async Task GuardRejectsSeedFromNewMigration()
    {
        var token = TestContext.Current.CancellationToken;
        await using var probe = new SeedProbe(OwnerConnection);
        await probe.Database.MigrateAsync(token);
        await using var db = new ResearchDb(OwnerConnection);
        var error = await Assert.ThrowsAsync<PostgresException>(() => CheckEmptyAsync(db, token));
        Assert.Contains("unexpected_seed", error.MessageText);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TransferOnlyCopiesExistingRows(bool existing)
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        if (existing)
        {
            db.Add(new AccountRow { CodexOwnerKey = "prior", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync(token);
        }
        await using var probe = new TransferProbe(OwnerConnection);
        await probe.Database.MigrateAsync(token);
        if (existing)
        {
            Assert.Equal("prior", await db.Database.SqlQueryRaw<string>(
                """SELECT owner_key AS "Value" FROM transferred""").SingleAsync(token));
        }
        else
        {
            await CheckEmptyAsync(db, token);
        }
    }

    internal sealed class SeedProbe(string connection) : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder options) => options.UseNpgsql(connection);
    }

    [DbContext(typeof(SeedProbe))]
    [Migration("20990101000001_SeedProbe")]
    public sealed class SeedProbeMigration : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql("CREATE TABLE unexpected_seed(id integer); INSERT INTO unexpected_seed VALUES (1);");
    }

    internal sealed class TransferProbe(string connection) : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder options) => options.UseNpgsql(connection);
    }

    [DbContext(typeof(TransferProbe))]
    [Migration("20990101000002_TransferProbe")]
    public sealed class TransferProbeMigration : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql("""
                CREATE TABLE transferred(owner_key text);
                INSERT INTO transferred SELECT codex_owner_key FROM accounts;
                """);
    }
}
