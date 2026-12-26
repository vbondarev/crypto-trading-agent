using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;
using Simulator.Application.Storage.Database;

namespace Simulator.Postgres.Tests;

public sealed class DefaultInitTests : TestDatabase
{
    protected override bool InitializeDirectory => false;

    [Fact]
    public async Task IsolatedExecutableUsesOnlySyntheticSeedNextToTheAssembly()
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Path.GetDirectoryName(Fixture.Settings)!;
        var assembly = typeof(Program).Assembly.Location;
        var name = Path.GetFileNameWithoutExtension(assembly);
        var binaries = AppContext.BaseDirectory;
        // Копируем только исполняемый профиль. Seed и конфигурацию уже создала фикстура.
        foreach (var file in Directory.EnumerateFiles(binaries, "*.dll", SearchOption.TopDirectoryOnly)
            .Append(Path.Combine(binaries, name + ".runtimeconfig.json"))
            .Append(Path.Combine(binaries, name + ".deps.json")))
        {
            Assert.False(File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint));
            await using var source = File.OpenRead(file);
            await using var output = new FileStream(Path.Combine(folder, Path.GetFileName(file)),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true);
            await source.CopyToAsync(output, token);
        }
        var process = new ProcessStartInfo("dotnet")
        {
            CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = folder,
        };
        process.ArgumentList.Add(Path.Combine(folder, Path.GetFileName(assembly)));
        process.ArgumentList.Add("--synthetic-default-init");
        var paths = new[] { "PATH", "DOTNET_ROOT", "SystemRoot", "TEMP", "TMP", "LD_LIBRARY_PATH" }
            .ToDictionary(key => key, Environment.GetEnvironmentVariable);
        process.Environment.Clear();
        foreach (var (key, path) in paths)
        {
            if (path != null)
            {
                process.Environment[key] = path;
            }
        }
        process.Environment["DEFAULT_INIT_TEST_DB"] = OwnerConnection;
        using var child = Process.Start(process)!;
        try
        {
            await child.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(60), token);
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync(CancellationToken.None);
            }
        }
        Assert.Equal(0, child.ExitCode);
        await using var db = new ResearchDb(OwnerConnection);
        Assert.True(await db.Database.SqlQueryRaw<bool>("""
            SELECT (SELECT count(*)=100 AND min(id)=1 AND max(id)=100 FROM coins)
                AND (SELECT count(*)=6 FROM project_sources)
                AND (SELECT ready FROM init_state WHERE id=1) AS "Value"
            """).SingleAsync(token));
    }

    internal static async Task<int> InitializeChildAsync()
    {
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("DEFAULT_INIT_TEST_DB"));
        if (settings.Host is not ("127.0.0.1" or "db") || settings.Database?.StartsWith("test_", StringComparison.Ordinal) != true ||
            !Guid.TryParseExact(settings.Database[5..], "N", out _) ||
            !Path.GetFileName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)).StartsWith(DirectoryFixture.CasePrefix, StringComparison.Ordinal))
        {
            return 2;
        }
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await using var db = new ResearchDb(settings.ConnectionString);
        var counts = await Migrator.Program.InitializeAsync(db, [], NullLogger.Instance, deadline.Token);
        return counts["coins"].Inserted == 100 ? 0 : 1;
    }
}
