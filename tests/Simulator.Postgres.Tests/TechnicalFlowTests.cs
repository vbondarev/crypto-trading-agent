using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Serilog;
using Simulator.Application.Storage.CandleHistory;
using Simulator.Application.Studies;
using Simulator.Contracts.Diagnostics;
using Simulator.Contracts.Studies;
using Simulator.WebApi.Integrations;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed class TechnicalFlowTests : TestDatabase
{
    [Fact]
    public async Task SingleStudyRequiresAcceptedEventsStructureAndJointConclusion()
    {
        var token = TestContext.Current.CancellationToken;
        var store = Stores();
        var history = Stores();
        using var log = new ResearchJournal(new LoggerConfiguration());
        var exchange = new SimulatedMinutes();
        var loader = history.Loader(exchange, null);
        var access = new HistoryAccess(history.Reader, history.Pages, exchange, loader, store.Research);
        var source = new MarketSource(exchange, store.Market, history.Reader, loader);
        var options = new StructureOptions { Window = 3, Period = 2, Multiplier = 1, Scales = ["D1", "H4", "H1", "M15"],
            PercentZones = [0.5m, 1], AtrZones = [0.25m, 0.5m], Reversals = [0.5m, 1, 2, 3, 5] };
        var mcp = new MarketMcp(new NewsSource(null, NewsFixture.Limits), source, store.Research, store.News, log, options);
        var start = DateTimeOffset.UnixEpoch.AddDays(60);
        var form = new Conditions("ATOMUSDT", "LONG", start, start.AddHours(6), 50, 500, 5, 50, 10, 10, 20);
        var run = (await store.Research.Create("flow", JsonSerializer.SerializeToElement(1), form, _ => Task.FromResult("v"),
            owner: "owner", profile: Guid.NewGuid(), token: token)).Run!;
        foreach (var symbol in run.Instruments())
        {
            await history.Importer.Import(Enumerable.Range(0, 360).Select(i =>
            {
                var t = start.ToUnixTimeMilliseconds() + i * 60000L;
                var price = 100 + (i / 15 % 3) * 2;
                return JsonSerializer.Serialize(new Minute(symbol, t, t + 60000, t + 60000,
                    price, price + 1, price - 1, price, 1, ResearchContract.Source));
            }), token);
        }
        run = (await store.Research.Change(run, run with
        {
            Session = "session", DataVersion = (await history.Reader.Revision(token)) + "-pin",
        }, token))!;
        async Task<string> Call(string name, object arguments)
        {
            var reply = await ResearchMcp.Invoke(run.Id, 1, "session", JsonSerializer.SerializeToElement(new
            {
                method = "tools/call", id = 1, @params = new { name, arguments },
            }), store.Research, store.News, log, access, mcp, token);
            var body = JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<IValueHttpResult>(reply).Value);
            return body.TryGetProperty("error", out _) ? "error" :
                body.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
        }
        var context = JsonDocument.Parse(await Call("context", new { })).RootElement;
        await Call("progress", new { contextHash = context.GetProperty("contextHash"), message = ResearchContract.Confirmed });
        var report = JsonDocument.Parse(await Call("market", new { })).RootElement;
        var choices = report.GetProperty("cells").EnumerateArray().Select(c =>
            c.GetProperty("key").GetString() + ":" + (c.GetProperty("count").GetInt32() == 0 ? "empty" : "limited")).ToArray();
        Assert.Equal("accepted", await Call("submitMarket", new { digest = report.GetProperty("digest"), choices }));
        var directory = JsonDocument.Parse(await Call("context", new { })).RootElement;
        var events = JsonDocument.Parse(await Call("events", new
        {
            sources = directory.GetProperty("sources"), selection = directory.GetProperty("selection"),
        })).RootElement;
        Assert.Equal("error", await Call("submitEvents", new { digest = "wrong", conclusion = "insufficient" }));
        Assert.Equal("error", await Call("technical", new { }));
        Assert.Equal("accepted", await Call("submitEvents", new { digest = events.GetProperty("digest"), conclusion = "insufficient" }));
        var summary = await Call("technical", new { });
        Assert.Equal(summary, await Call("technical", new { }));
        var data = JsonDocument.Parse(summary).RootElement;
        Assert.Equal(run.Id, data.GetProperty("run").GetString());
        Assert.True(data.GetProperty("newsGap").GetBoolean());
        var detail = JsonDocument.Parse(await Call("technical", new { scale = "M15", offset = 0 })).RootElement;
        Assert.Equal(100, detail.GetProperty("samples")[0].GetProperty("bar").GetProperty("close").GetDecimal());
        var digest = data.GetProperty("digest").GetString()!;
        var conclusion = data.GetProperty("conclusion").GetString()!;
        Assert.Contains("неполное", conclusion);
        Assert.Contains("BTCUSDT", conclusion);
        Assert.Contains("M15", conclusion);
        Assert.Equal("error", await Call("submitTechnical", new { digest, conclusion = "other" }));
        Assert.Equal("accepted", await Call("submitTechnical", new { digest, conclusion }));
        var latest = (await store.Research.Read(run.Id, token))!;
        var final = ResearchTransitions.Transition(latest, new(CoordinatorStatus.Done));
        Assert.Equal(ResearchStatus.MarketReady, final.State);
        await store.Research.Change(latest, final, token);
        var saved = await Stores().Research.Technical(run.Id, digest, token);
        Assert.NotNull(saved);
        Assert.DoesNotContain("percentZones", saved);
        Assert.DoesNotContain("multiplier", saved);
        var accepted = TechnicalReport.Decode(saved);
        Assert.Equal(conclusion, accepted.Conclusion);
        var budget = new CandleBudget();
        budget.Update(64000000, 100);
        using var cache = new CandleCache(budget, token);
        var cached = Stores(cache: cache);
        var cachedSource = new MarketSource(exchange, cached.Market, cached.Reader, cached.Loader(exchange, null));
        var replay = await cachedSource.Structure(final, options, _ => Task.CompletedTask, token);
        Assert.Equal(JsonSerializer.Serialize(accepted.Structure), JsonSerializer.Serialize(replay));
        var fullNews = new NewsAnalysis.Report(replay.Start, replay.End,
            [new("example", "complete", replay.Start, replay.End)], [], "sample");
        var marketData = JsonSerializer.Deserialize<MarketAnalysis.Report>((await store.Research.Calculation(run.Id, token))!,
            ResearchProtocol.Json)!;
        var full = TechnicalReport.Compose(replay, marketData, fullNews, "test");
        Assert.False(full.NewsGap);
        Assert.Equal(JsonSerializer.Serialize(accepted.Structure), JsonSerializer.Serialize(full.Structure));
        options.Window = 7;
        var changed = await cachedSource.Structure(final, options, _ => Task.CompletedTask, token);
        Assert.NotEqual(replay.Configuration, changed.Configuration);
        Assert.NotEmpty(replay.Scales.Single(s => s.Name == "M15").Points);
        Assert.Empty(changed.Scales.Single(s => s.Name == "M15").Points);
        Assert.Equal(saved, await Stores().Research.Technical(run.Id, digest, token));
    }
}
