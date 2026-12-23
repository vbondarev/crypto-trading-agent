using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Simulator.Application.Storage;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed class SchemaTests : TestDatabase
{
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
                await Assert.ThrowsAsync<InvalidOperationException>(() => app.Resolve(symbol, token));
            }
            await transaction.CommitAsync(token);
        }
        await CheckEmptyAsync(db, token);

        await DirectoryInitializer.InitializeAsync(db, DirectoryInitializer.DefaultFiles(), NullLogger.Instance, token);
        Assert.True(await store.DirectoryReadyAsync(token));
        await db.Database.ExecuteSqlRawAsync("DELETE FROM instruments WHERE id=-2", token);
        await using var write = await app.Database.BeginTransactionAsync(token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.Resolve("ETHUSDT", token));
        Assert.Empty(await app.Instruments("ETHUSDT").ToListAsync(token));
        Assert.Equal("SOLUSDT", (await app.Resolve("SOLUSDT", token)).Symbol);
        await write.CommitAsync(token);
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
