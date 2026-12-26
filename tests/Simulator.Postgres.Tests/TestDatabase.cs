using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;
using Simulator.Application.Storage.Database;
using Simulator.Application.Storage.Seeding;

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

    protected string Connection { get; private set; } = null!;

    public async ValueTask DisposeAsync()
    {
        await using var db = new ResearchDb(OwnerConnection);
        try
        {
            await db.Database.EnsureDeletedAsync(CancellationToken.None);
        }
        finally
        {
            Fixture?.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
