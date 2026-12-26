using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Serilog;
using Simulator.Contracts.Diagnostics;
using Simulator.Contracts.Studies;
using Simulator.WebApi.Integrations;
using Xunit;
using Simulator.Application.Storage.CandleHistory;
using Simulator.Application.Storage.Database;
using Simulator.Application.Storage.News;
using Simulator.Application.Storage.Repositories;
using Simulator.Application.Storage.Seeding;

namespace Simulator.Postgres.Tests;

using Research = Simulator.Contracts.Studies.Research;

public sealed class ImportedNewsTests : TestDatabase
{
    private sealed class Feeds : HttpMessageHandler, IHttpClientFactory
    {
        internal readonly ConcurrentQueue<string> Requests = [];
        internal string Title { get; set; } = "Late title";

        public HttpClient CreateClient(string name) => new(this, false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            Assert.Equal("example.org", uri.Host);
            Requests.Enqueue(uri.AbsolutePath);
            return Task.FromResult(uri.AbsolutePath == "/second"
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"""
                        <rss><channel>
                        <item><title>{Title}</title><link>https://example.org/article</link>
                        <description>Late article</description><pubDate>Sat, 1 Jun 2024 12:00:00 GMT</pubDate></item>
                        <item><title>Undated</title><link>https://example.org/undated</link>
                        <pubDate>2024-06-01</pubDate></item>
                        </channel></rss>
                        """),
                });
        }
    }

    private static async Task ImportAsync(ResearchDb db, bool first, bool second, bool general, CancellationToken token)
    {
        var files = new Dictionary<string, string>();
        async Task Add(string table, object rows)
        {
            var path = Path.GetTempFileName();
            files.Add(table, path);
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { version = table switch { "coins" => 4, "instruments" or "project_sources" => 2, _ => 1 }, rows }), token);
        }

        try
        {
            var ids = new[] { "first", "second", "general" };
            await Add("coins", new[]
            {
                new { id = 1, symbol = "BTC", name = "Synthetic base", network = new Dictionary<string, string?> { ["bitcoin"] = null }, instrument = SyntheticDirectory.Instrument("BTCUSDT") },
            });
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO coins(symbol,name,network) SELECT 'WBTC','Synthetic wrapped',jsonb_build_object('ethereum','synthetic')
                WHERE NOT EXISTS (SELECT FROM coins WHERE symbol='WBTC')
                """, token);
            await Add("project_sources", ids.Take(2).Select(id => new
            {
                symbol = "BTCUSDT", asset = "coin:1", url = "https://example.org/" + id,
                host = "example.org", format = "rss", proof = "synthetic", status = "verified", channel_id = id,
            }));
            await Add("news_channels", ids.Select(id => new
            {
                id, publisher = id == "general" ? "world" : "bitcoin", format = "rss",
                url = "https://example.org/" + id, topic = id,
                enabled = id == "first" ? first : id == "second" ? second : general,
                parameters = new { }, verification = "verified", checked_at = "2024-05-01T00:00:00Z",
                automatic = true, proof = "synthetic", limitations = "test",
            }));
            await Add("news_publishers", new[] { "bitcoin", "world" }.Select(id => new
            {
                id, name = id, category = id == "world" ? "crypto" : "project",
                purpose = "primary", competence = "", reserve = false, selected = true,
            }));
            await DirectoryInitializer.InitializeAsync(db, files, NullLogger.Instance, token);
        }
        finally
        {
            foreach (var path in files.Values)
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task ImportedSelectionFlowsThroughMcpWithoutLeakingLaterRevisionsOrChangingPinnedResearch()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        await db.Database.ExecuteSqlRawAsync("UPDATE news_channels SET enabled=false", token);
        var store = new ResearchStore(Connection);
        using var feeds = new Feeds();
        using var log = new ResearchJournal(new LoggerConfiguration());
        var options = NewsFixture.Limits;
        var archive = new NewsCache(store, new CandleBudget(), options, token);
        var exchange = new SimulatedMinutes();
        var history = new History(store);
        var mcp = new MarketMcp(new NewsSource(feeds, options, archive),
            new MarketSource(exchange, store, history, new HistoryLoader(history, exchange, null)), store, log);
        async Task<Research> Create(string symbol)
        {
            var start = DateTimeOffset.Parse("2024-06-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
            var form = new Conditions(symbol, "LONG", start, start.AddDays(1), 50, 500, 5, 50, 10, 10, 20);
            var key = Guid.NewGuid().ToString();
            var run = (await store.Create(key, JsonSerializer.SerializeToElement(form), form, _ => Task.FromResult("v"),
                owner: key, profile: Guid.NewGuid(), token: token)).Run!;
            return (await store.Change(run, run with
            {
                ContextRead = true, Sequence = 2, Session = key, MarketDigest = "market", DataVersion = "1-pin",
            }, token))!;
        }

        async Task<string> Events(Research run, NewsSelection selected)
        {
            var reply = await mcp.Invoke(run, JsonSerializer.SerializeToElement(1), "events", JsonSerializer.SerializeToElement(new
            {
                sources = selected.Channels.Select(c => c.Id), selection = selected.Key(run.Id, run.MarketDigest!),
            }), token);
            return JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<IValueHttpResult>(reply).Value)
                .GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
        }

        await ImportAsync(db, true, true, false, token);
        var run = await Create("BTCUSDT");
        var selected = await mcp.SelectionAsync(run, token);
        Assert.Equal(new[] { "first", "second" }, selected.Channels.Select(x => x.Id));
        var model = await Events(run, selected);
        var pinned = (await store.News(run.Id, token))!;
        Assert.Contains(MarketMcp.ReadReport(pinned).Acquisition!, x => x.Source == "second" && x.Status.Contains("503"));
        Assert.Equal(new[] { "/first", "/second" }, feeds.Requests.Order());
        Assert.DoesNotContain("Late title", model);
        Assert.DoesNotContain("Undated", model);
        Assert.Empty(JsonSerializer.Deserialize<JsonElement>(model).GetProperty("observations").EnumerateArray());
        var observed = await store.SelectNewsAsync("BTCUSDT", token);
        var article = observed.Channels.Single(c => c.Id == "first");
        var day = (await archive.RangeAsync(observed, article, 0, long.MaxValue, token))!;
        Assert.Contains(day.Versions, v => v.Item.Title == "Late title");

        feeds.Title = "Corrected late title";
        await ImportAsync(db, true, false, false, token);
        var next = await Create("BTCUSDT");
        var active = await mcp.SelectionAsync(next, token);
        Assert.True(active.Generation > selected.Generation);
        Assert.Equal("first", Assert.Single(active.Channels).Id);
        var after = await Events(next, active);
        Assert.DoesNotContain(feeds.Title, after);
        Assert.Empty(JsonSerializer.Deserialize<JsonElement>(after).GetProperty("observations").EnumerateArray());
        var corrected = await store.SelectNewsAsync("BTCUSDT", token);
        var revisions = (await archive.RangeAsync(corrected, Assert.Single(corrected.Channels), 0, long.MaxValue, token))!;
        Assert.Contains(revisions.Versions, v => v.Item.Title == feeds.Title);
        Assert.Contains(revisions.Versions, v => v.Item.Title == "Late title");
        Assert.Equal(1, feeds.Requests.Count(x => x == "/second"));

        var wrapped = await Create("WBTCUSDT");
        var missing = await mcp.SelectionAsync(wrapped, token);
        Assert.Empty(missing.Channels);
        await Events(wrapped, missing);
        var report = MarketMcp.ReadReport((await store.News(wrapped.Id, token))!);
        Assert.Contains("Нет допущенных источников", Assert.Single(report.Acquisition!).Status);

        await ImportAsync(db, false, false, true, token);
        foreach (var symbol in new[] { "BTCUSDT", "WBTCUSDT" })
        {
            var shared = Assert.Single((await store.SelectNewsAsync(symbol, token)).Channels);
            Assert.Equal("general", shared.Id);
            Assert.Null(shared.Asset);
        }
        Assert.Equal(model, await Events(run, selected));
        var reopened = (await new ResearchStore(Connection).News(run.Id, token))!;
        Assert.Equal(pinned.Digest, reopened.Digest);
        Assert.Equal(pinned.Evidence, reopened.Evidence);
        Assert.Equal(pinned.Report, reopened.Report);
    }
}
