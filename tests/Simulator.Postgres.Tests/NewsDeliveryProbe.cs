using System.Text.Json;
using Simulator.WebApi.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Serilog;
using Simulator.Application.Storage;
using Simulator.Application.Studies;
using Simulator.Contracts.Diagnostics;
using Simulator.Contracts.Studies;
using Simulator.WebApi.Integrations;
using Xunit;
using History = Simulator.Application.Storage.History;

namespace Simulator.Postgres.Tests;

// Explicit, local-only probe. Never load the developer's credentials or use a persistent database.
internal sealed class NewsDeliveryProbe : TestDatabase
{
    private sealed class PublicClient(NewsOptions limits) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(NewsTransport.Handler())
        {
            Timeout = TimeSpan.FromSeconds(limits.RequestSeconds),
            MaxResponseContentBufferSize = limits.ResponseBytes,
        };
    }

    internal static async Task<int> ExecuteAsync(string id, string reviewedUrl, string proof, CancellationToken token)
    {
        var target = IsolatedConnection();
        await using var db = new ResearchDb(target);
        try
        {
            await db.Database.MigrateAsync(token);
            await DirectoryInitializer.InitializeAsync(db, DirectoryInitializer.DefaultFiles(),
                Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, token);
            var store = new ResearchStore(new NpgsqlConnectionStringBuilder(target) { Options = "-c role=research_app" }.ConnectionString);
            // A trial is confined to a fresh isolated database. Each HTTP request still passes normal admission.
            var defaults = await store.SelectNewsAsync("ETHUSDT", token);
            Assert.DoesNotContain(defaults.Channels, x => x.Publisher is "3" or "117");
            await db.Database.ExecuteSqlAsync($"UPDATE news_channels SET enabled=false WHERE id<>{id}", token);
            var trial = !defaults.Channels.Any(c => c.Id == id);
            if (trial)
            {
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE news_publishers SET reserve=false,purpose='discovery'
                    WHERE reserve AND id=(SELECT publisher FROM news_channels WHERE id={id})
                    """, token);
                Assert.True(new Uri(proof).Scheme == "https");
                Assert.Equal(1, await db.Database.ExecuteSqlAsync($"""
                    UPDATE news_channels SET enabled=true,verification='trial',proof={proof},checked_at=now(),automatic=false
                    WHERE id={id} AND url={reviewedUrl}
                    """, token));
            }
            var selected = Assert.Single((await store.SelectNewsAsync("ETHUSDT", token)).Channels);
            Assert.Equal(reviewedUrl, selected.Url);
            Assert.Equal(trial, selected.Trial);
            Assert.True(NewsSource.Trusted(selected));

            var config = new ConfigurationBuilder()
                .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: false).Build();
            var limits = config.GetRequiredSection("News").Get<NewsOptions>()!;
            Assert.True(limits.Valid);
            var cache = new NewsCache(store, new CandleBudget(), limits, token);
            var source = new NewsSource(new PublicClient(limits), limits, cache);
            foreach (var year in new[] { 2026, 2024 })
            {
                var start = new DateTimeOffset(year, year == 2024 ? 1 : 12, 1, 0, 0, 0, TimeSpan.Zero);
                var end = year == 2024 ? start.AddYears(1) : start.AddDays(21);
                for (var repeat = 0; repeat < 2; repeat++)
                {
                    await StudyAsync(store, source, selected.Format, start, end, repeat, token);
                }
            }
            await db.Database.ExecuteSqlAsync($"UPDATE news_channels SET enabled=false WHERE id={id}", token);
            Assert.Empty((await store.SelectNewsAsync("ETHUSDT", token)).Channels);
            return 0;
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }

    private static async Task StudyAsync(ResearchStore store, NewsSource news, string channelFormat, DateTimeOffset start, DateTimeOffset end,
        int repeat, CancellationToken token)
    {
        var (run, response, before, after, utc) = await ExerciseAsync(store, news, start, end, Guid.NewGuid().ToString("N"), token);
        var row = (await store.News(run.Id, token))!;
        var pinned = JsonSerializer.Deserialize<NewsAnalysis.Report>(row.Report, ResearchStore.Json)!;
        Assert.Empty(pinned.Events);
        await InspectAsync(store, news, channelFormat, start, end, repeat, token, run, before, after, utc, row, pinned);
    }

    internal static async Task<(Research Run, string Response, long Before, long After, DateTimeOffset Utc)> ExerciseAsync(
        ResearchStore store, NewsSource news, DateTimeOffset start, DateTimeOffset end, string owner, CancellationToken token)
    {
        using var log = new ResearchJournal(new LoggerConfiguration());
        var exchange = new SimulatedMinutes();
        var history = new History(store);
        var loader = new HistoryLoader(history, exchange, null);
        var access = new HistoryAccess(history, exchange, loader, store);
        var market = new MarketMcp(news, new MarketSource(exchange, store, history, loader), store, log);
        var form = new Conditions("ETHUSDT", "LONG", start, end, 50, 500, 5, 50, 10, 10, 20);
        var key = Guid.NewGuid().ToString("N");
        var run = (await store.Create(key, JsonSerializer.SerializeToElement(form), form, _ => Task.FromResult("v"),
            owner: owner, profile: Guid.NewGuid(), token: token)).Run!;
        run = (await store.Change(run, run with { Sequence = 1, Session = key, DataVersion = (await history.Revision(token)) + "-fixture" }, token))!;
        async Task<string> Call(string name, object arguments)
        {
            var reply = await ResearchMcp.Invoke(run.Id, run.Generation, key, JsonSerializer.SerializeToElement(new
            {
                method = "tools/call", id = 1, @params = new { name, arguments },
            }), store, log, access, market, token);
            return JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<IValueHttpResult>(reply).Value)
                .GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
        }
        await Call("context", new { });
        MarketInput Input(string symbol)
        {
            var rows = Enumerable.Range(-200, 202).Select(i =>
            {
                var at = start.AddHours(i).ToUnixTimeMilliseconds();
                return new Minute(symbol, at - MarketInput.Hour, at, at, 100, 101, 99, 100, 1, MarketInput.HourSource);
            }).ToArray();
            return new(symbol, rows, rows[^2..], "synthetic", true);
        }
        var report = MarketAnalysis.Calculate(run, run.Instruments().Select(Input).ToArray(), token);
        var body = JsonSerializer.Serialize(report, ResearchStore.Json);
        await store.SaveCalculation(run.Id, body, token);
        var choices = report.Horizons.SelectMany(h => h.Cells).Select(c => c.Key + ":" + MarketInterpretation.Verdict(c));
        Assert.Equal("accepted", await Call("submitMarket", new { digest = ResearchStore.Hash(body), choices }));
        using var context = JsonDocument.Parse(await Call("context", new { }));
        var args = new { sources = context.RootElement.GetProperty("sources"), selection = context.RootElement.GetProperty("selection") };
        var before = news.PublisherRequests;
        var utc = DateTimeOffset.UtcNow;
        var response = await Call("events", args);
        var after = news.PublisherRequests;
        Assert.Equal(response, await Call("events", args));
        Assert.Equal(after, news.PublisherRequests);
        return (run, response, before, after, utc);
    }

    private static async Task InspectAsync(ResearchStore store, NewsSource news, string channelFormat, DateTimeOffset start,
        DateTimeOffset end, int repeat, CancellationToken token, Research run, long before, long after, DateTimeOffset utc,
        NewsRow row, NewsAnalysis.Report pinned)
    {
        await using var db = store.Open();
        var since = utc.ToUnixTimeMilliseconds();
        var observed = await db.Set<PublicationObservationRow>().Where(x => x.Observed >= since)
            .Select(x => x.PublicationId).Distinct().ToArrayAsync(token);
        var ids = observed.ToHashSet();
        var versions = (await store.Revisions(long.MaxValue, token)).Where(v => ids.Contains(v.Id)).ToArray();
        var dates = versions.Select(v => v.Item.Published).ToArray();
        await Console.Out.WriteLineAsync(JsonSerializer.Serialize(new
        {
            utc, start, end, repeat, run.Id, row.Sources, row.Digest, requests = after - before,
            trial = pinned.Roles!.Single().Trial, pinned.Acquisition, distinct = dates.Length, first = dates.Min(), last = dates.Max(),
            inWindow = dates.Count(at => at >= start.ToUnixTimeMilliseconds() && at < end.ToUnixTimeMilliseconds()),
            observations = channelFormat == "bls1"
                ? versions.Select(v => JsonSerializer.Deserialize<JsonElement>(v.Item.Text))
                    .Select(r => new { period = r.GetProperty("period").GetString(), value = r.GetProperty("value").GetDecimal() })
                    .OrderBy(r => r.period).ToArray() : null,
            examples = versions.OrderByDescending(v => v.Item.Published).Take(2).Select(v =>
                new { v.Id, v.Item.Url, v.Item.Title, v.Item.Published, length = v.Item.Text.Length }),
            historical = versions.Where(v => v.Item.Published >= start.ToUnixTimeMilliseconds() &&
                v.Item.Published < end.ToUnixTimeMilliseconds()).OrderBy(v => v.Item.Published).Take(1)
                .Select(v => new { v.Id, v.Item.Url, v.Item.Title, v.Item.Published }),
        }).AsMemory(), token);
    }
}
