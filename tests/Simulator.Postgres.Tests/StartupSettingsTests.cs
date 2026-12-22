using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Simulator.WebApi.Configuration;
using Simulator.WebApi.Extensions;
using Simulator.WebApi.Integrations;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed class StartupSettingsTests
{
    [Fact]
    public void CoordinatorRequiresProfileDirectoryOnlyForRealSessions()
    {
        var config = Settings();
        var services = new ServiceCollection();
        services.AddResearchOptions(config, config, ["coordinator"]);
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<CodexOptions>>();
        var error = Assert.Throws<InvalidSetting>(() => options.Value);
        Assert.Contains("CODEX_HOME", error.Message);
        config["CODEX_HOME"] = "profiles-at-start";
        Assert.Equal("profiles-at-start", options.Value.Home);
        config["CODEX_HOME"] = "changed";
        Assert.Equal("profiles-at-start", options.Value.Home);
    }

    [Fact]
    public async Task SimulatedLoginUsesStartupModeWithoutProfileFiles()
    {
        var config = Settings();
        config["CODEX_SIMULATION"] = "1";
        var services = new ServiceCollection();
        services.AddResearchOptions(config, config, ["coordinator"]);
        services.AddCodexRuntime();
        await using var provider = services.BuildServiceProvider();
        var profiles = provider.GetRequiredService<ProfileDirectory>();
        var response = await profiles.Exchange(Guid.NewGuid(), "begin", TestContext.Current.CancellationToken);
        var status = Assert.IsAssignableFrom<Microsoft.AspNetCore.Http.IStatusCodeHttpResult>(response);
        Assert.Equal(200, status.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WebRegistersMarketSourceAndSessions(bool simulated)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_ => new Simulator.Application.Diagnostics.ResearchJournal(new Serilog.LoggerConfiguration()));
        var environment = new ConfigurationBuilder().AddInMemoryCollection().Build();
        environment["CODEX_SIMULATION"] = simulated ? "1" : "0";
        services.AddResearchOptions(SettingsExtensions.LoadSettings(environment, "."), environment, []);
        services.AddResearchPresentation();
        services.AddCoordinatorClient();
        services.Configure<PostgresOptions>(options => options.ConnectionString = "Host=localhost");
        services.AddResearchStorage(import: true);
        services.AddMarketData();
        await using var provider = services.BuildServiceProvider();
        var source = provider.GetRequiredService<IBybitMinutes>();
        Assert.IsType(simulated ? typeof(SimulatedMinutes) : typeof(BybitMinutes), source);
        Assert.Null(provider.GetRequiredService<HistoryLoader>().Space(1));
        Assert.NotNull(provider.GetRequiredService<BrowserSessions>());
        Assert.Null(provider.GetService<ProfileDirectory>());
    }

    [Fact]
    public async Task StartupUsesFileThenEnvironmentThenAliasesAndFreezesOptions()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, """
                {
                  "CODEX_SIMULATION":"1", "RESEARCH_DEBUG":false, "RESEARCH_HOME":"ignored",
                  "Coordinator":{"TimeoutSeconds":7}, "Storage":{"Directory":"external"},
                  "ResearchWorker":{"PollMilliseconds":100}
                }
                """, token);
            var environment = new ConfigurationBuilder().AddInMemoryCollection().Build();
            environment["RESEARCH_SETTINGS"] = path;
            environment["ResearchWorker:PollMilliseconds"] = "123";
            environment["Storage:Bundle"] = "nested";
            environment["BUNDLE"] = "alias";
            environment["Serilog:MinimumLevel"] = "Debug";
            environment["DOTNET_RUNNING_IN_CONTAINER"] = "true";
            var settings = SettingsExtensions.LoadSettings(environment, Path.Combine(Path.GetTempPath(), "wwwroot"));
            var services = new ServiceCollection();
            services.AddResearchOptions(settings, environment, []);
            using var provider = services.BuildServiceProvider();
            provider.ValidateResearchSettings([]);
            environment["ResearchWorker:PollMilliseconds"] = "0";
            var storage = provider.GetRequiredService<IOptions<StorageOptions>>().Value;
            Assert.False(storage.Simulated);
            Assert.Equal("external", storage.Directory);
            Assert.Equal("alias", storage.Bundle);
            Assert.Equal(TimeSpan.FromMilliseconds(123), provider.GetRequiredService<IOptions<ResearchWorkerOptions>>().Value.Poll);
            Assert.Equal(TimeSpan.FromSeconds(7), provider.GetRequiredService<IOptions<CoordinatorOptions>>().Value.Timeout);
            Assert.True(provider.GetRequiredService<IOptions<CandleCacheOptions>>().Value.InContainer);
            Assert.Equal(Serilog.Events.LogEventLevel.Debug, provider.GetRequiredService<IOptions<JournalOptions>>().Value.Level);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(true, "Migrations", "research_owner")]
    [InlineData(false, "Application", "research_app")]
    public async Task DatabaseReadsOnlySelectedSecret(bool migrate, string role, string username)
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.GetTempFileName();
        try
        {
            var config = SettingsExtensions.LoadSettings(Settings(), ".");
            config["Postgres:Application:SecretFile"] = path + "-missing";
            config["Postgres:Migrations:SecretFile"] = path + "-missing";
            config[$"Postgres:{role}:SecretFile"] = path;
            var options = config.GetRequiredSection("Postgres").Get<PostgresOptions>()!;
            await File.WriteAllTextAsync(path, "synthetic;value\r\n", token);
            var connection = new Npgsql.NpgsqlConnectionStringBuilder(await options.ConnectionAsync(migrate, token));
            Assert.Equal(username, connection.Username);
            Assert.True(connection.Password == "synthetic;value");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => options.ConnectionAsync(migrate, new CancellationToken(true)));
            File.Delete(path);
            var error = await Assert.ThrowsAsync<InvalidSetting>(() => options.ConnectionAsync(migrate, token));
            Assert.Contains($"Postgres:{role}:SecretFile", error.Message);
            Assert.DoesNotContain(path, error.ToString());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ImportIgnoresWebSettingsAndWebRejectsInvalidAddressWithoutDisclosingValue()
    {
        var environment = Settings();
        environment["Coordinator:Address"] = "https://private.invalid";
        var settings = SettingsExtensions.LoadSettings(environment, ".");
        var services = new ServiceCollection();
        services.AddResearchOptions(settings, environment, ["import"]);
        using var import = services.BuildServiceProvider();
        import.ValidateResearchSettings(["import"]);
        Assert.Null(import.GetRequiredService<IOptions<StorageOptions>>().Value.Bundle);
        var web = new ServiceCollection();
        web.AddResearchOptions(settings, environment, []);
        using var provider = web.BuildServiceProvider();
        var error = Assert.Throws<InvalidSetting>(() => provider.ValidateResearchSettings([]));
        Assert.Contains("Coordinator:Address", error.Message);
        Assert.DoesNotContain("private", error.ToString());
    }

    private static IConfiguration Settings() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Codex:McpAddress"] = "http://web:8081",
            ["Codex:InterruptSeconds"] = "10",
            ["Codex:CompletionSeconds"] = "15",
        }).Build();
}
