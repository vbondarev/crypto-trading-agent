using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Simulator.Application.Storage;
using Xunit;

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
    protected virtual bool InitializeDirectory => true;

    public async ValueTask InitializeAsync()
    {
        await using var db = new ResearchDb(OwnerConnection);
        await db.Database.MigrateAsync(TestContext.Current.CancellationToken);
        if (InitializeDirectory)
        {
            await DirectoryInitializer.InitializeAsync(db, DirectoryInitializer.DefaultFiles(),
                NullLogger.Instance, TestContext.Current.CancellationToken);
        }
        Connection = new NpgsqlConnectionStringBuilder(OwnerConnection) { Options = "-c role=research_app" }.ConnectionString;
    }

    protected string Connection { get; private set; } = null!;

    public async ValueTask DisposeAsync()
    {
        await using var db = new ResearchDb(OwnerConnection);
        await db.Database.EnsureDeletedAsync(CancellationToken.None);
        GC.SuppressFinalize(this);
    }
}
