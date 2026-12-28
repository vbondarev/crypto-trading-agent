using Microsoft.Extensions.DependencyInjection;
using Simulator.Application.Storage.Repositories;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using Serilog;
using Simulator.Contracts.Diagnostics;
using Simulator.Contracts.Studies;
using Simulator.WebApi.Integrations;
using Xunit;
using Simulator.Persistence.Database;
using Simulator.Application.Storage.News;

namespace Simulator.Postgres.Tests;

public sealed class NewsRecoveryTests : TestDatabase
{
    [Fact]
    public async Task LostSessionRetainsSubsetAndRejectsOldCaller()
    {
        var token = TestContext.Current.CancellationToken;
        var settings = new Npgsql.NpgsqlConnectionStringBuilder(Connection)
        {
            MaxPoolSize = 2, Timeout = 5, ApplicationName = "news-recovery",
        };
        var store = Stores(settings.ConnectionString);
        using var log = new ResearchJournal(new LoggerConfiguration());
        var exchange = new SimulatedMinutes();
        var history = Stores(settings.ConnectionString);
        var loader = history.Loader(exchange, null);
        var access = new HistoryAccess(history.Reader, history.Pages, exchange, loader, store.Research);
        var market = new MarketMcp(new NewsSource(null, NewsFixture.Limits), new MarketSource(exchange, store.Market, history.Reader, loader), store.Research, store.News, log);
        var start = DateTimeOffset.UnixEpoch.AddDays(1);
        var form = new Conditions("ATOMUSDT", "LONG", start, start.AddDays(1), 50, 500, 5, 50, 10, 10, 20);
        var run = (await store.Research.Create("test", JsonSerializer.SerializeToElement(1), form, _ => Task.FromResult("v"),
            owner: "owner", profile: Guid.NewGuid(), token: token)).Run!;
        run = (await store.Research.Change(run, run with
        {
            ContextRead = true, Sequence = 2, Session = "first", MarketDigest = "market", DataVersion = "1-pin",
        }, token))!;
        Task<IResult> Call(int generation, string session, string name, object arguments) =>
            ResearchMcp.Invoke(run.Id, generation, session, JsonSerializer.SerializeToElement(new
            {
                method = "tools/call", id = 1, @params = new { name, arguments },
            }), store.Research, store.News, log, access, market, token);
        static string Text(IResult reply) => JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<IValueHttpResult>(reply).Value)
            .GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
        await using var owner = new ResearchDb(OwnerConnection);
        await Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.ExecuteSqlRawAsync(owner.Database,
            "UPDATE news_channels SET automatic=false; UPDATE news_channels SET automatic=true,verification='verified',checked_at=now(),proof='test' WHERE id IN ('Bybit','Fed')", token);
        var first = JsonSerializer.Deserialize<JsonElement>(Text(await Call(1, "first", "context", new { })));
        var selected = new { sources = new[] { "Bybit", "Fed" }, selection = first.GetProperty("selection") };
        var loading = new NewsSource(null, NewsFixture.Limits);
        var proposed = new NewsSelection.Request(await store.News.SelectNewsAsync(form.Symbol, token), loading.Settings,
            0, form.End.ToUnixTimeMilliseconds());
        // Only one connection for the lock and the saved request. Simulate a competing
        // collector with its own pool while the first one is still inside collect.
        var collector = Stores(new Npgsql.NpgsqlConnectionStringBuilder(Connection)
        {
            MaxPoolSize = 1, Timeout = 2, ApplicationName = "news-collector",
        }.ConnectionString);
        await using var competing = store.CreateScope();
        var contender = competing.ServiceProvider.GetRequiredService<IResearchNews>();
        var competingDb = competing.ServiceProvider.GetRequiredService<ResearchDb>();
        Assert.Null(await collector.News.WithRequestAsync(run, proposed, async snapshot =>
        {
            Assert.Contains("Fed", snapshot.Selection.Channels.Select(x => x.Id));
            Assert.NotEmpty(snapshot.Selection.Exclusions);
            Assert.NotNull(await store.News.RequestAsync(run.Id, token));
            Assert.Null(await contender.WithRequestAsync(run, proposed, _ => throw new InvalidOperationException(), token));
            Assert.Equal(System.Data.ConnectionState.Closed, competingDb.Database.GetDbConnection().State);
            return null; // Simulate an interrupted operation before pinning.
        }, token));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            collector.News.WithRequestAsync(run, proposed, _ =>
            {
                cancellation.Cancel();
                return Task.FromCanceled<PinnedNews?>(cancellation.Token);
            }, cancellation.Token));
        // A different pool must be able to acquire the session lock after cancellation.
        var reacquired = false;
        await store.News.WithRequestAsync(run, proposed, _ =>
        {
            reacquired = true;
            return Task.FromResult<PinnedNews?>(null);
        }, token);
        Assert.True(reacquired);

        var limited = NewsFixture.Limits;
        limited.Sources = limited.ModelItems = 1;
        market = new MarketMcp(new NewsSource(null, limited), new MarketSource(exchange, store.Market, history.Reader, loader), store.Research, store.News, log);
        Assert.Single((await market.SelectionAsync(run, token)).Channels);
        var original = Text(await Call(1, "first", "events", selected));
        Assert.Equal(20, MarketMcp.ReadReport((await store.News.News(run.Id, token))!).ModelLimit);
        Assert.Equal(original, Text(await Call(1, "first", "events", selected)));
        await SupplyChannelAsync(owner, "Fed", row => row["enabled"] = false, token);
        Assert.Equal(original, Text(await Call(1, "first", "events", selected)));
        run = (await store.Research.Read(run.Id, token))!;
        Assert.Equal("events", run.Issued!.Tool);
        run = (await store.Research.Change(run, run with { Session = "second", Generation = 2, ContextRead = false }, token))!;
        var context = JsonSerializer.Deserialize<JsonElement>(Text(await Call(2, "second", "context", new { })));
        Assert.Equal(selected.sources, context.GetProperty("pinnedSources").Deserialize<string[]>());
        Assert.Equal(first.GetProperty("roles").GetRawText(), context.GetProperty("roles").GetRawText());
        Assert.Equal(404, Assert.IsAssignableFrom<IStatusCodeHttpResult>(await Call(1, "first", "events", selected)).StatusCode);
        Assert.Equal(original, Text(await Call(2, "second", "events", new { selected.sources, selection = context.GetProperty("selection") })));
        var digest = JsonSerializer.Deserialize<JsonElement>(original).GetProperty("digest").GetString();
        Assert.Equal("accepted", Text(await Call(2, "second", "submitEvents", new { digest, conclusion = "coverage" })));
        Assert.NotNull((await store.Research.Read(run.Id, token))!.NewsConclusion);
        Assert.Equal(1, await owner.NewsRequests.CountAsync(token));
        Assert.Equal(1, await owner.ResearchNews.CountAsync(token));

        await owner.Database.ExecuteSqlAsync($"UPDATE research_news SET digest={new string('0', 64)} WHERE run_id={Guid.Parse(run.Id)}", token);
        Assert.False((await store.News.News(run.Id, token))!.IsIntact);
        foreach (var (tool, arguments) in new (string, object)[]
        {
            ("events", new { }),
            ("submitEvents", new { }),
            ("events", new { sources = new[] { "other" }, selection = "different" }),
        })
        {
            var reply = await Call(2, "second", tool, arguments);
            var error = JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<IValueHttpResult>(reply).Value).GetProperty("error");
            Assert.Equal(-32602, error.GetProperty("code").GetInt32());
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => Call(2, "second", "events", selected));
    }
}
