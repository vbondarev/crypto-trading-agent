using Simulator.Coordinator.Configuration;
using Simulator.Coordinator.Extensions;
using Simulator.Coordinator.Integrations;
using Simulator.DatabaseHosting.Configuration;
using Simulator.DatabaseHosting.Extensions;
using Simulator.DatabaseHosting.Integrations;
using Simulator.Hosting.Configuration;
using Simulator.Hosting.Extensions;
using Simulator.Importer.Extensions;
using Simulator.Migrator.Extensions;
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
    [Theory]
    [InlineData("web", true, true, true, false, true)]
    [InlineData("coordinator", false, false, false, true, true)]
    [InlineData("import", true, true, false, false, true)]
    [InlineData("migrate", true, false, false, false, false)]
    public void RegistersOnlySettingsUsedByMode(string mode, bool database, bool storage, bool web, bool codex, bool journal)
    {
        var environment = Settings();
        var services = new ServiceCollection();
        Register(services, SettingsExtensions.LoadSettings(environment, "."), environment, mode);
        Assert.Equal(database, Registered<PostgresOptions>());
        Assert.Equal(storage, Registered<StorageOptions>());
        Assert.Equal(web, Registered<CoordinatorOptions>());
        Assert.Equal(web, Registered<ResearchWorkerOptions>());
        Assert.Equal(web, Registered<CandleCacheOptions>());
        Assert.Equal(codex, Registered<CodexOptions>());
        Assert.Equal(journal, Registered<JournalOptions>());

        bool Registered<T>() where T : class => services.Any(d => d.ServiceType == typeof(IConfigureOptions<T>));
    }

    [Fact]
    public void CoordinatorRequiresProfileDirectoryOnlyForRealSessions()
    {
        var config = Settings();
        var services = new ServiceCollection();
        services.AddCoordinatorSettings(config, config);
        using var provider = services.BuildServiceProvider();
        var error = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<CodexOptions>());
        Assert.Contains("CODEX_HOME", error.Message);
        config["CODEX_HOME"] = "profiles-at-start";
        using var restarted = services.BuildServiceProvider();
        Assert.Equal("profiles-at-start", restarted.GetRequiredService<CodexOptions>().Home);
        config["CODEX_HOME"] = "changed";
        Assert.Equal("profiles-at-start", restarted.GetRequiredService<CodexOptions>().Home);
    }

    [Fact]
    public async Task SimulatedLoginNeedsNoProfileFiles()
    {
        var config = Settings();
        config["CODEX_SIMULATION"] = "1";
        var services = new ServiceCollection();
        services.AddCoordinatorSettings(config, config);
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
        services.AddSingleton(_ => new Simulator.Contracts.Diagnostics.ResearchJournal(new Serilog.LoggerConfiguration()));
        var environment = new ConfigurationBuilder().AddInMemoryCollection().Build();
        environment["CODEX_SIMULATION"] = simulated ? "1" : "0";
        services.AddWebSettings(SettingsExtensions.LoadSettings(environment, "."), environment);
        services.AddResearchPresentation();
        services.AddCoordinatorClient();
        services.AddSingleton(new Simulator.Application.Storage.ResearchStore("Host=localhost"));
        services.AddSingleton<Simulator.Application.Storage.History>();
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
            services.AddWebSettings(settings, environment);
            using var provider = services.BuildServiceProvider();
            await provider.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(token);
            environment["ResearchWorker:PollMilliseconds"] = "0";
            var storage = provider.GetRequiredService<StorageOptions>();
            Assert.False(storage.Simulated);
            Assert.Equal("external", storage.Directory);
            Assert.Equal("alias", storage.Bundle);
            Assert.Equal("/archive", storage.Archive);
            Assert.Equal(TimeSpan.FromMilliseconds(123), provider.GetRequiredService<ResearchWorkerOptions>().Poll);
            Assert.Equal(TimeSpan.FromSeconds(7), provider.GetRequiredService<CoordinatorOptions>().Timeout);
            Assert.True(provider.GetRequiredService<CandleCacheOptions>().InContainer);
            Assert.Equal(Serilog.Events.LogEventLevel.Debug, provider.GetRequiredService<JournalOptions>().Level);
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
            var services = new ServiceCollection();
            Register(services, config, Settings(), migrate ? "migrate" : "import");
            using var provider = services.BuildServiceProvider();
            await provider.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(token);
            var options = provider.GetRequiredService<PostgresOptions>();
            await File.WriteAllTextAsync(path, "synthetic;value\r\n", token);
            var connection = new Npgsql.NpgsqlConnectionStringBuilder(await PostgresConnection.CreateAsync(options, token));
            Assert.Equal(username, connection.Username);
            Assert.True(connection.Password == "synthetic;value");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PostgresConnection.CreateAsync(options, new CancellationToken(true)));
            File.Delete(path);
            var error = await Assert.ThrowsAsync<InvalidSetting>(() => PostgresConnection.CreateAsync(options, token));
            Assert.Contains($"Postgres:{role}:SecretFile", error.Message);
            Assert.DoesNotContain(path, error.ToString());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ImportIgnoresWebSettingsAndWebRejectsInvalidAddressWithoutDisclosingValue()
    {
        var environment = Settings();
        environment["Coordinator:Address"] = "https://private.invalid";
        var settings = SettingsExtensions.LoadSettings(environment, ".");
        var services = new ServiceCollection();
        services.AddImportSettings(settings, environment);
        using var import = services.BuildServiceProvider();
        await import.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(TestContext.Current.CancellationToken);
        Assert.Null(import.GetRequiredService<StorageOptions>().Bundle);
        var web = new ServiceCollection();
        web.AddWebSettings(settings, environment);
        using var provider = web.BuildServiceProvider();
        var error = await Assert.ThrowsAsync<OptionsValidationException>(async () =>
            await provider.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(TestContext.Current.CancellationToken));
        Assert.Contains("Coordinator:Address", error.Message);
        Assert.DoesNotContain("private", error.ToString());
    }

    [Theory]
    [InlineData("web", "ResearchWorker:PollMilliseconds", "1.5")]
    [InlineData("web", "ResearchWorker:PollMilliseconds", "1,5")]
    [InlineData("web", "Coordinator:TimeoutSeconds", "0.125")]
    [InlineData("coordinator", "Codex:InterruptSeconds", "1,5")]
    [InlineData("coordinator", "Codex:CompletionSeconds", "1.5")]
    [InlineData("web", "ResearchWorker:PollMilliseconds", "0")]
    [InlineData("web", "ResearchWorker:PollMilliseconds", "PRIVATE-MARKER")]
    [InlineData("web", "Coordinator:TimeoutSeconds", "2147483648")]
    [InlineData("coordinator", "Codex:InterruptSeconds", "0x10")]
    [InlineData("coordinator", "Codex:CompletionSeconds", "#10")]
    [InlineData("web", "Coordinator:TimeoutSeconds", "2147484")]
    [InlineData("coordinator", "Codex:InterruptSeconds", "-1")]
    [InlineData("coordinator", "Codex:CompletionSeconds", "2147484")]
    [InlineData("import", "Postgres:Application:Username", "")]
    [InlineData("import", "Storage:Directory", " ")]
    [InlineData("migrate", "Postgres:Migrations:SecretFile", "")]
    [InlineData("migrate", "Postgres:Port", "PRIVATE-MARKER")]
    public async Task InvalidUsedSettingFailsBeforeHostStarts(string mode, string key, string value)
    {
        var environment = Settings();
        environment["CODEX_SIMULATION"] = "1";
        environment[key] = value;
        var services = new ServiceCollection();
        Register(services, SettingsExtensions.LoadSettings(environment, "."), environment, mode);
        using var provider = services.BuildServiceProvider();
        var error = await Assert.ThrowsAsync<OptionsValidationException>(async () =>
            await provider.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(TestContext.Current.CancellationToken));
        Assert.Contains(key, error.Message);
        Assert.DoesNotContain("PRIVATE-MARKER", error.ToString());
    }

    [Theory]
    [InlineData("n/a", 0)]
    [InlineData("101", 0)]
    [InlineData("-1", 0)]
    [InlineData("0", 0)]
    [InlineData("100", 100)]
    public async Task InvalidBudgetDisablesCacheOnly(string raw, int expected)
    {
        var environment = Settings();
        environment["CandleCache:Percent"] = raw;
        var services = new ServiceCollection();
        services.AddWebSettings(SettingsExtensions.LoadSettings(environment, "."), environment);
        using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(TestContext.Current.CancellationToken);
        var options = provider.GetRequiredService<CandleCacheOptions>();
        Assert.Equal(expected, options.Percent);
        Assert.Equal(["BTCUSDT", "ETHUSDT"], options.WarmupSymbols);
        Assert.Same(provider.GetRequiredService<IOptionsMonitor<CandleCacheOptions>>().CurrentValue, options);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InvalidJsonReportsOnlySource(bool defaults)
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "{PRIVATE-MARKER", TestContext.Current.CancellationToken);
            var environment = Settings();
            environment["RESEARCH_SETTINGS"] = path;
            var error = Assert.Throws<InvalidSetting>(() =>
                SettingsExtensions.LoadSettings(environment, Path.Combine(Path.GetTempPath(), "wwwroot"), defaults ? path : null));
            Assert.StartsWith(defaults ? "appsettings.json" : "RESEARCH_SETTINGS", error.Message);
            Assert.DoesNotContain(path, error.ToString());
            Assert.DoesNotContain("PRIVATE-MARKER", error.ToString());
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static IConfiguration Settings() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Codex:McpAddress"] = "http://web:8081",
            ["Codex:InterruptSeconds"] = "10",
            ["Codex:CompletionSeconds"] = "15",
        }).Build();

    [Theory]
    [InlineData("web", true)]
    [InlineData("web", false)]
    [InlineData("import", true)]
    [InlineData("import", false)]
    public async Task StorageIsReadyForEitherFirstConsumer(string mode, bool historyFirst)
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "synthetic", token);
            var environment = Settings();
            environment["Postgres:Application:SecretFile"] = path;
            var services = new ServiceCollection();
            Register(services, SettingsExtensions.LoadSettings(environment, "."), environment, mode);
            if (mode == "web")
            {
                services.AddResearchStorage();
            }
            else
            {
                services.AddHistory();
            }
            await using var provider = services.BuildServiceProvider();
            await provider.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(token);
            var options = provider.GetRequiredService<PostgresOptions>();
            var before = (options.Host, options.Port, options.Database, options.Role, options.Username, options.SecretFile);
            await provider.PrepareDatabaseAsync(token);
            File.Delete(path);
            if (historyFirst)
            {
                Assert.NotNull(provider.GetRequiredService<Simulator.Application.Storage.History>());
            }
            var store = provider.GetRequiredService<Simulator.Application.Storage.ResearchStore>();
            Assert.NotNull(provider.GetRequiredService<Simulator.Application.Storage.History>());
            Assert.Same(store, provider.GetRequiredService<Simulator.Application.Storage.ResearchStore>());
            Assert.Equal(before, (options.Host, options.Port, options.Database, options.Role, options.Username, options.SecretFile));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MissingCacheBudgetKeepsDefault()
    {
        var services = new ServiceCollection();
        var settings = Settings();
        services.AddWebSettings(settings, settings);
        using var provider = services.BuildServiceProvider();
        Assert.Equal(25, provider.GetRequiredService<CandleCacheOptions>().Percent);
    }

    [Theory]
    [InlineData("web")]
    [InlineData("coordinator")]
    [InlineData("import")]
    [InlineData("migrate")]
    public async Task EnvironmentOverridesExternalFileBeforeValidation(string mode)
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, """
                {
                  "Postgres":{"Port":"invalid"},
                  "ResearchWorker":{"PollMilliseconds":"invalid"},
                  "Codex":{"InterruptSeconds":"invalid"},
                  "Kestrel":{"Endpoints":{"Untrusted":{"Url":"http://example.invalid:9001"}}}
                }
                """, token);
            var environment = Settings();
            environment["RESEARCH_SETTINGS"] = path;
            environment["Postgres:Port"] = "5433";
            environment["ResearchWorker:PollMilliseconds"] = "125";
            environment["Codex:InterruptSeconds"] = "17";
            environment["CODEX_SIMULATION"] = "1";
            var services = new ServiceCollection();
            Register(services, SettingsExtensions.LoadSettings(environment, "."), environment, mode);
            await using var provider = services.BuildServiceProvider();
            await provider.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(token);
            if (mode == "coordinator")
            {
                Assert.Equal(TimeSpan.FromSeconds(17), provider.GetRequiredService<CodexOptions>().Interrupt);
            }
            else
            {
                Assert.Equal(5433, provider.GetRequiredService<PostgresOptions>().Port);
            }
            if (mode == "web")
            {
                Assert.Equal(TimeSpan.FromMilliseconds(125), provider.GetRequiredService<ResearchWorkerOptions>().Poll);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void Register(IServiceCollection services, IConfiguration settings, IConfiguration environment, string mode)
    {
        Action<IServiceCollection, IConfiguration, IConfiguration> register = mode switch
        {
            "web" => WebSettings.AddWebSettings,
            "coordinator" => CoordinatorSettings.AddCoordinatorSettings,
            "import" => ImportSettings.AddImportSettings,
            "migrate" => MigrationSettings.AddMigrationSettings,
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        };
        register(services, settings, environment);
    }
}
