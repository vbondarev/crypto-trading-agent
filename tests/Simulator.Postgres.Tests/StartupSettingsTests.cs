using Simulator.Application.Storage.CandleHistory;
using Microsoft.Extensions.Hosting;
using Simulator.Persistence.Database;
using Simulator.Application.Storage.Repositories;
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

public sealed class StartupSettingsTests : IAsyncLifetime
{
    private SyntheticDirectory fixture = null!;

    public async ValueTask InitializeAsync()
    {
        fixture = await DirectoryFixture.CreateCaseAsync();
        await SyntheticDirectory.WriteSettingsAsync(fixture.Settings, TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        fixture?.Dispose();
        return ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData("web", true, true, true, false, true)]
    [InlineData("coordinator", false, false, false, true, true)]
    [InlineData("import", true, true, false, false, true)]
    [InlineData("migrate", true, false, false, false, false)]
    public void RegistersOnlySettingsUsedByMode(string mode, bool database, bool storage, bool web, bool codex, bool journal)
    {
        var environment = Settings();
        var services = new ServiceCollection();
        Register(services, SettingsExtensions.LoadSettings(environment, ".", fixture.Settings), environment, mode);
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
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder();
        builder.Host.UseDefaultServiceProvider(options =>
        {
            options.ValidateScopes = true;
            options.ValidateOnBuild = true;
        });
        var services = builder.Services;
        services.AddSingleton(_ => new Simulator.Contracts.Diagnostics.ResearchJournal(new Serilog.LoggerConfiguration()));
        var environment = new ConfigurationBuilder().AddInMemoryCollection().Build();
        environment["CODEX_SIMULATION"] = simulated ? "1" : "0";
        services.AddWebSettings(SettingsExtensions.LoadSettings(environment, ".", fixture.Settings), environment);
        services.AddResearchPresentation();
        services.AddCoordinatorClient();
        services.AddResearchStorage();
        services.AddMarketData();
        services.AddCandleCache();
        services.AddResearchProcessing();
        await using var application = builder.Build();
        var provider = application.Services;
        var hosted = provider.GetServices<IHostedService>().ToArray();
        Assert.Contains(hosted, x => x is Simulator.WebApi.Background.ResearchWorker);
        Assert.Contains(hosted, x => x is Simulator.WebApi.Background.ResearchDelivery);
        Assert.Contains(hosted, x => x is Simulator.WebApi.Background.CandleWarmup);
        var source = provider.GetRequiredService<IBybitMinutes>();
        Assert.IsType(simulated ? typeof(SimulatedMinutes) : typeof(BybitMinutes), source);
        Assert.Null(provider.GetRequiredService<HistoryLoader>().Space(1));
        Assert.NotNull(provider.GetRequiredService<BrowserSessions>());
        Assert.Null(provider.GetService<ProfileDirectory>());
    }

    [Fact]
    public async Task CancelledOperationDisposesItsContext()
    {
        var services = new ServiceCollection();
        services.AddStorage(_ => "Host=localhost");
        await using var root = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var operation = new ScopedOperation<ResearchDb>(root.GetRequiredService<IServiceScopeFactory>());
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        ResearchDb? captured = null;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation.Run(async db =>
        {
            captured = db;
            await cancellation.CancelAsync();
            cancellation.Token.ThrowIfCancellationRequested();
        }));
        Assert.NotNull(captured);
        Assert.Throws<ObjectDisposedException>(() => captured.ChangeTracker);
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
            var settings = SettingsExtensions.LoadSettings(environment, Path.Combine(Path.GetTempPath(), "wwwroot"), fixture.Settings);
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
    [InlineData(false, """{"Username":"test","Password":"synthetic","Bls":"PRIVATE-MARKER"}""")]
    [InlineData(false, """{"Username":"test","Password":"synthetic","Fred":"PRIVATE-MARKER"}""")]
    [InlineData(true, """{"Username":"test","Password":"synthetic","Fred":"PRIVATE-MARKER","Fred":"second"}""")]
    [InlineData(true, """{"Username":"test","Password":"synthetic","Migrations":"PRIVATE-MARKER"}""")]
    [InlineData(true, """{"Username":"test","Password":"synthetic","Bls":""}""")]
    [InlineData(true, """{"Username":"PRIVATE-MARKER"}""")]
    [InlineData(true, """{"Username":"test","Password":null}""")]
    [InlineData(true, """{"Username":""")]
    public async Task ProjectionRejectsExcessAndMalformedValues(bool web, string input)
    {
        var options = new PostgresOptions
        {
            Web = web,
            OpenProjection = () => new MemoryStream(System.Text.Encoding.UTF8.GetBytes(input)),
        };
        var error = await Assert.ThrowsAsync<InvalidSetting>(() =>
            RoleProjection.ReadAsync(options, TestContext.Current.CancellationToken));
        Assert.DoesNotContain("PRIVATE-MARKER", error.ToString());
    }

    [Fact]
    public async Task NewsKeysBelongOnlyToWebProjection()
    {
        var options = new PostgresOptions
        {
            Web = true,
            OpenProjection = () => new MemoryStream(
                """{"Username":"test","Password":"synthetic","Bls":"one","Fred":"two"}"""u8.ToArray()),
        };
        var projection = await RoleProjection.ReadAsync(options, TestContext.Current.CancellationToken);
        Assert.Equal("one", projection.Bls);
        Assert.Equal("two", projection.Fred);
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
            var config = SettingsExtensions.LoadSettings(Settings(), ".", fixture.Settings);
            var services = new ServiceCollection();
            Register(services, config, Settings(), migrate ? "migrate" : "import");
            using var provider = services.BuildServiceProvider();
            await provider.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(token);
            var options = provider.GetRequiredService<PostgresOptions>();
            options.OpenProjection = () => File.OpenRead(path);
            await File.WriteAllTextAsync(path, System.Text.Json.JsonSerializer.Serialize(new { Username = username, Password = "synthetic;value" }), token);
            var connection = new Npgsql.NpgsqlConnectionStringBuilder(await PostgresConnection.CreateAsync(options, token));
            Assert.Equal(username, connection.Username);
            Assert.True(connection.Password == "synthetic;value");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PostgresConnection.CreateAsync(options, new CancellationToken(true)));
            File.Delete(path);
            var error = await Assert.ThrowsAsync<InvalidSetting>(() => PostgresConnection.CreateAsync(options, token));
            Assert.Contains($"Postgres:{role}", error.Message);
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
        var settings = SettingsExtensions.LoadSettings(environment, ".", fixture.Settings);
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
    [InlineData("coordinator", "Codex:CoordinatorModel", " ")]
    [InlineData("coordinator", "Codex:CoordinatorModel", " test")]
    [InlineData("coordinator", "Codex:CoordinatorModel", "test\nmodel")]
    [InlineData("coordinator", "Codex:CoordinatorReasoningEffort", "1")]
    [InlineData("coordinator", "Codex:CoordinatorReasoningEffort", "unknown")]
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
        Register(services, SettingsExtensions.LoadSettings(environment, ".", fixture.Settings), environment, mode);
        using var provider = services.BuildServiceProvider();
        var error = await Assert.ThrowsAsync<OptionsValidationException>(async () =>
            await provider.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(TestContext.Current.CancellationToken));
        Assert.Contains(key, error.Message);
        Assert.DoesNotContain("PRIVATE-MARKER", error.ToString());
    }

    [Theory]
    [InlineData("Fred")]
    [InlineData("BLS_API_KEY")]
    [InlineData("Postgres:Password")]
    [InlineData("Application:Password")]
    [InlineData("News:Bls")]
    public void PublicSettingsCannotSupplyLocalCredentials(string key)
    {
        var settings = Settings();
        settings[key] = "PRIVATE-MARKER";
        var error = Assert.Throws<InvalidSetting>(() => SettingsExtensions.LoadSettings(settings, ".", fixture.Settings));
        Assert.DoesNotContain("PRIVATE-MARKER", error.ToString());
    }

    [Theory]
    [InlineData("OperationSeconds", "1")]
    [InlineData("Parallelism", "33")]
    [InlineData("Sources", "0")]
    [InlineData("Items", "1")]
    [InlineData("ResponseBytes", "16777217")]
    [InlineData("ContextHours", "0")]
    public async Task RejectInvalidNewsBudget(string key, string value)
    {
        var environment = Settings();
        environment["News:" + key] = value;
        var services = new ServiceCollection();
        services.AddWebSettings(SettingsExtensions.LoadSettings(environment, ".", fixture.Settings), environment);
        using var provider = services.BuildServiceProvider();
        var error = await Assert.ThrowsAsync<OptionsValidationException>(async () =>
            await provider.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(TestContext.Current.CancellationToken));
        Assert.Contains("News", error.Message);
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
        services.AddWebSettings(SettingsExtensions.LoadSettings(environment, ".", fixture.Settings), environment);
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
                SettingsExtensions.LoadSettings(environment, Path.Combine(Path.GetTempPath(), "wwwroot"), defaults ? path : fixture.Settings));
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
            ["Codex:CoordinatorModel"] = "synthetic",
            ["Codex:CoordinatorReasoningEffort"] = "medium",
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
            await File.WriteAllTextAsync(path, """{"Username":"test","Password":"synthetic"}""", token);
            var environment = Settings();
            var services = new ServiceCollection();
            Register(services, SettingsExtensions.LoadSettings(environment, ".", fixture.Settings), environment, mode);
            if (mode == "web")
            {
                services.AddResearchStorage();
            }
            else
            {
                services.AddHistory();
            }
            await using var root = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
            await root.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(token);
            var options = root.GetRequiredService<PostgresOptions>();
            options.OpenProjection = () => File.OpenRead(path);
            var before = (options.Host, options.Port, options.Database, options.Role, options.Web, options.OpenProjection);
            await root.PrepareDatabaseAsync(token);
            await using var scope = root.CreateAsyncScope();
            var provider = scope.ServiceProvider;
            await using var other = root.CreateAsyncScope();
            File.Delete(path);
            if (historyFirst)
            {
                Assert.NotNull(provider.GetRequiredService<IHistoryReader>());
            }
            var store = provider.GetRequiredService<ResearchStore>();
            Assert.NotNull(provider.GetRequiredService<IHistoryReader>());
            var db = provider.GetRequiredService<ResearchDb>();
            Assert.Same(db, provider.GetRequiredService<ResearchDb>());
            Assert.NotSame(db, other.ServiceProvider.GetRequiredService<ResearchDb>());
            Assert.NotSame(store, other.ServiceProvider.GetRequiredService<IResearchStore>());
            void CheckScoped<TContract, TImplementation>() where TContract : class where TImplementation : class, TContract
            {
                var instance = Assert.IsType<TImplementation>(provider.GetRequiredService<TContract>());
                Assert.Same(instance, provider.GetRequiredService<TContract>());
                Assert.NotSame(instance, other.ServiceProvider.GetRequiredService<TContract>());
            }

            CheckScoped<IHistoryReader, PostgresHistoryReader>();
            CheckScoped<ICandleWriter, PostgresCandleWriter>();
            CheckScoped<IHistoryPages, PostgresHistoryPages>();
            CheckScoped<IPageReservations, PostgresPageReservations>();
            Assert.Same(provider.GetRequiredService<PostgresHistoryReader>(), provider.GetRequiredService<IHistoryReader>());
            Assert.Same(store, provider.GetRequiredService<IResearchStore>());
            Assert.Same(store, provider.GetRequiredService<IResearchJournal>());
            Assert.Same(store, provider.GetRequiredService<IResearchFeed>());
            Assert.Same(store, provider.GetRequiredService<IResearchReports>());
            var inputs = Assert.IsType<MarketInputStore>(provider.GetRequiredService<IMarketInputs>());
            Assert.Same(inputs, provider.GetRequiredService<IMarketInputs>());
            var archive = Assert.IsType<PublicNewsStore>(provider.GetRequiredService<INewsStorage>());
            Assert.Same(archive, provider.GetRequiredService<INewsStorage>());
            var news = Assert.IsType<ResearchNewsStore>(provider.GetRequiredService<IResearchNews>());
            Assert.Same(news, provider.GetRequiredService<IResearchNews>());
            Assert.Equal(before, (options.Host, options.Port, options.Database, options.Role, options.Web, options.OpenProjection));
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
            Register(services, SettingsExtensions.LoadSettings(environment, ".", fixture.Settings), environment, mode);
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
