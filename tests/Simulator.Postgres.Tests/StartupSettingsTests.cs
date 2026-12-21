using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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
        var error = Assert.Throws<InvalidSetting>(() => config.CodexSettings(simulated: false));
        Assert.Contains("CODEX_HOME", error.Message);
        config["CODEX_HOME"] = "profiles-at-start";
        var options = config.CodexSettings(simulated: false);
        config["CODEX_HOME"] = "changed";
        Assert.Equal("profiles-at-start", options.Home);
    }

    [Fact]
    public async Task SimulatedLoginUsesStartupModeWithoutProfileFiles()
    {
        var options = Settings().CodexSettings(simulated: true);
        var services = new ServiceCollection();
        services.AddCodexRuntime(options);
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
        services.AddResearchPresentation(simulated);
        services.AddCoordinatorClient(new CoordinatorOptions(new Uri("http://coordinator"), TimeSpan.FromSeconds(5)));
        services.AddResearchStorage(new StorageOptions(".", null, null), "Host=localhost");
        services.AddMarketData(simulated, postgresSpacePath: null);
        await using var provider = services.BuildServiceProvider();
        var source = provider.GetRequiredService<IBybitMinutes>();
        Assert.IsType(simulated ? typeof(SimulatedMinutes) : typeof(BybitMinutes), source);
        Assert.Null(provider.GetRequiredService<HistoryLoader>().Space(1));
        Assert.NotNull(provider.GetRequiredService<BrowserSessions>());
        Assert.Null(provider.GetService<ProfileDirectory>());
    }

    private static IConfiguration Settings() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Codex:McpAddress"] = "http://web:8081",
            ["Codex:InterruptSeconds"] = "10",
            ["Codex:CompletionSeconds"] = "15",
        }).Build();
}
