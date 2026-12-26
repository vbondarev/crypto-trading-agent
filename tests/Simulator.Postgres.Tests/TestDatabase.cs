using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;
using Simulator.Persistence.Database;
using Simulator.Persistence.Seeding;

namespace Simulator.Postgres.Tests;

public abstract class TestDatabase : IAsyncLifetime
{
    protected static string IsolatedConnection()
    {
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("RESEARCH_TEST_DATABASE"));
        if (settings.Database != "research_test" || settings.Host is not ("127.0.0.1" or "db"))
        {
            throw new InvalidOperationException("Нужна изолированная база research_test.");
        }

        settings.Database = "test_" + Guid.NewGuid().ToString("N");
        return settings.ConnectionString;
    }

    protected string OwnerConnection { get; } = IsolatedConnection();
    private protected SyntheticDirectory Fixture { get; private set; } = null!;
    protected virtual bool MacroOnly => false;
    protected virtual bool WithoutEther => false;
    protected virtual bool InitializeDirectory => true;

    public async ValueTask InitializeAsync()
    {
        await using var db = new ResearchDb(OwnerConnection);
        var token = TestContext.Current.CancellationToken;
        Fixture = await DirectoryFixture.CreateCaseAsync();
        await Fixture.WriteAsync(token, WithoutEther, MacroOnly);
        await db.Database.MigrateAsync(token);
        if (InitializeDirectory)
        {
            await DirectoryInitializer.InitializeAsync(db, Fixture.Files(),
                NullLogger.Instance, token);
        }
        Connection = new NpgsqlConnectionStringBuilder(OwnerConnection) { Options = "-c role=research_app" }.ConnectionString;
    }

    private readonly System.Collections.Concurrent.ConcurrentBag<TestStores> providers = [];

    private protected TestStores Stores(string? connection = null, Simulator.Application.Storage.CandleHistory.ICandleCache? cache = null)
    {
        var stores = new TestStores(connection ?? Connection, cache);
        providers.Add(stores);
        return stores;
    }

    protected string Connection { get; private set; } = null!;

    private protected async Task<SeedCounts> SupplyAsync(ResearchDb owner, string table, Action<JsonArray> change,
        CancellationToken token)
    {
        var path = Fixture.Files()[table];
        var document = JsonNode.Parse(await File.ReadAllTextAsync(path, token))!;
        change(document["rows"]!.AsArray());
        await File.WriteAllTextAsync(path, document.ToJsonString(), token);
        var files = new Dictionary<string, string> { [table] = path };
        return (await DirectoryInitializer.InitializeAsync(owner, files, NullLogger.Instance, token))[table];
    }

    private protected Task<SeedCounts> SupplyChannelAsync(ResearchDb owner, string id, Action<JsonObject> change,
        CancellationToken token) =>
        SupplyAsync(owner, "news_channels", rows =>
            change(rows.Single(row => row!["id"]!.GetValue<string>() == id)!.AsObject()), token);

    private protected static async Task FailWritesAsync(ResearchDb db, CancellationToken token)
    {
        // Воспроизводим код исчерпания места только в тестовой БД, без заполнения диска хоста.
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION fail_write() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE SQLSTATE '53100'; END; $$;
            CREATE CONSTRAINT TRIGGER fail_commit AFTER INSERT ON research_changes
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION fail_write();
            CREATE TRIGGER fail_import BEFORE INSERT ON candle_versions
                FOR EACH ROW EXECUTE FUNCTION fail_write();
            """, token);
    }

    public async ValueTask DisposeAsync()
    {
        await using var db = new ResearchDb(OwnerConnection);
        try
        {
            await db.Database.EnsureDeletedAsync(CancellationToken.None);
        }
        finally
        {
            foreach (var stores in providers)
            {
                stores.Dispose();
            }
            Fixture?.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
