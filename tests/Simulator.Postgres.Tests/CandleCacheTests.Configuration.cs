using Simulator.DatabaseHosting.Extensions;
using Simulator.Application.Storage.CandleHistory;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using Simulator.Contracts.Diagnostics;
using Simulator.WebApi.Background;
using Simulator.WebApi.Configuration;
using Simulator.WebApi.Extensions;
using Simulator.WebApi.Integrations;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed partial class CandleCacheTests
{
    private static CandleCacheOptions DefaultOptions() =>
        new() { WarmupSymbols = ["BTCUSDT", "ETHUSDT"] };

    [Fact]
    public async Task WarmupUsesConfiguredSymbols()
    {
        var token = TestContext.Current.CancellationToken;
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Fixture.Settings)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CandleCache:Percent"] = "35",
                ["CandleCache:WarmupSymbols:0"] = "SOLUSDT",
                ["CandleCache:WarmupSymbols:2"] = "ATOMUSDT",
            }).Build();
        var source = new Exchange();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = Path.GetDirectoryName(Fixture.Settings) });
        using var journal = new ResearchJournal(new LoggerConfiguration());
        builder.Services.AddSingleton(journal);
        builder.Services.AddSingleton<TimeProvider>(new Clock { Now = Hour });
        builder.Services.AddSingleton<IBybitMinutes>(source);
        builder.Services.AddStorage(_ => Connection);
        builder.Services.AddSingleton(sp => new HistoryLoader(sp.GetRequiredService<CandleReader>(),
            sp.GetRequiredService<HistoryPreparation>(), sp.GetRequiredService<ScopedReservations>(), source, null));
        builder.Services.AddWebSettings(configuration, configuration);
        builder.Services.AddCandleCache();
        await using var app = builder.Build();
        Assert.Equal(35, app.Services.GetRequiredService<CandleCacheOptions>().Percent);
        var worker = Assert.Single(app.Services.GetServices<IHostedService>().OfType<CandleWarmup>());
        configuration["CandleCache:WarmupSymbols:0"] = "XRPUSDT";
        await worker.Warm(token);
        Assert.Equal(["SOLUSDT", "ETHUSDT", "ATOMUSDT"], source.Downloaded.Select(x => x.Symbol).Distinct());
        foreach (var symbol in new[] { "SOLUSDT", "ETHUSDT", "ATOMUSDT" })
        {
            Assert.Equal(60, source.Downloaded.Count(x => x.Symbol == symbol && x.Minutes == 1));
            Assert.Single(source.Downloaded, x => x.Symbol == symbol && x.Minutes == 60);
        }
    }
}
