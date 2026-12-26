using System.Text.Json;
using Serilog;
using Simulator.Contracts.Diagnostics;
using Simulator.Contracts.Studies;
using Simulator.WebApi.Integrations;
using Xunit;
using Simulator.Application.Storage.Repositories;

namespace Simulator.Postgres.Tests;

using History = Simulator.Application.Storage.CandleHistory.History;

public sealed class FullDirectorySelectionTests : TestDatabase
{
    [Fact]
    public async Task OrdinaryLimitAdmitsAllThreeSeriesAlongsideOtherChannels()
    {
        var token = TestContext.Current.CancellationToken;
        using var settings = JsonDocument.Parse(await File.ReadAllTextAsync(Fixture.Settings, token));
        var options = settings.RootElement.GetProperty("News").Deserialize<Simulator.WebApi.Configuration.NewsOptions>()!;
        Assert.Equal(128, options.Sources);
        var store = new ResearchStore(Connection);
        var start = new DateTimeOffset(2024, 6, 1, 0, 0, 0, TimeSpan.Zero);
        var form = new Conditions("BTCUSDT", "LONG", start, start.AddDays(1), 50, 500, 5, 50, 10, 10, 20);
        var run = (await store.Create("full", JsonSerializer.SerializeToElement(form), form, _ => Task.FromResult("v"),
            owner: "owner", profile: Guid.NewGuid(), token: token)).Run!;
        Assert.True(run.Active);
        var exchange = new SimulatedMinutes();
        var history = new History(store);
        var loader = new HistoryLoader(history, exchange, null);
        using var log = new ResearchJournal(new LoggerConfiguration());
        var market = new MarketMcp(new NewsSource(null, options), new MarketSource(exchange, store, history, loader), store, log);
        var selection = await market.SelectionAsync(run, token);
        Assert.Contains(selection.Channels, item => item.Id == "Fed");
        Assert.Contains(selection.Channels, item => item.Id == "OKX");
        foreach (var (id, format, series) in new[]
        {
            ("PAYEMS", "fred", "PAYEMS"), ("bls2-CPI", "bls2", "CUUR0000SA0"),
            ("bls2-employment", "bls2", "CES0000000001"),
        })
        {
            var item = Assert.Single(selection.Channels, entry => entry.Id == id);
            Assert.False(item.Trial);
            Assert.Null(item.Asset);
            Assert.Equal(format, item.Format);
            if (format == "fred")
            {
                using var parameters = JsonDocument.Parse(item.Parameters);
                Assert.Equal(series, parameters.RootElement.GetProperty("series").GetString());
            }
            else
            {
                Assert.EndsWith("/" + series, item.Url);
            }
        }
    }
}
