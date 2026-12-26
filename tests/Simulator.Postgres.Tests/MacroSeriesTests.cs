using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Serilog;
using Simulator.Application.Studies;
using Simulator.Contracts.Diagnostics;
using Simulator.Contracts.Studies;
using Simulator.DatabaseHosting.Configuration;
using Simulator.DatabaseHosting.Integrations;
using Simulator.WebApi.Integrations;
using Xunit;
using Simulator.Application.Storage.Database;
using Simulator.Application.Storage.Entities;
using Simulator.Application.Storage.Repositories;
using Simulator.Application.Storage.Seeding;

namespace Simulator.Postgres.Tests;

using History = Simulator.Application.Storage.CandleHistory.History;

public sealed class MacroSeriesTests : TestDatabase
{
    protected override bool MacroOnly => true;

    private static readonly string[] All = ["PAYEMS", "bls2-CPI", "bls2-employment"];
    private const string BlsMarker = "fixture-only-bls";
    private const string FredMarker = "fixture-only-fred";

    private sealed class Provider(string scenario) : HttpMessageHandler, IHttpClientFactory
    {
        internal readonly ConcurrentBag<string> Calls = [];
        public HttpClient CreateClient(string name) => new(this, false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            Assert.Equal("https", uri.Scheme);
            static HttpResponseMessage Reply(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

            if (uri.Host == "api.stlouisfed.org")
            {
                Calls.Add("PAYEMS");
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("/fred/series/observations", uri.AbsolutePath);
                var parameters = QueryHelpers.ParseQuery(uri.Query);
                Assert.Equal("PAYEMS", parameters["series_id"].ToString());
                Assert.Equal(FredMarker, parameters["api_key"].ToString());
                Assert.Equal("2024-05-25", parameters["realtime_start"].ToString());
                Assert.Equal("2024-06-01", parameters["realtime_end"].ToString());
                return scenario == "outage" ? new(HttpStatusCode.ServiceUnavailable) : Reply("""
                    {"observations":[{"date":"2024-05-01","realtime_start":"2024-06-01",
                     "realtime_end":"2024-06-01","value":"234"}]}
                    """);
            }

            Assert.Equal("api.bls.gov", uri.Host);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/publicAPI/v2/timeseries/data/", uri.AbsolutePath);
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var body = json.RootElement;
            Assert.Equal(BlsMarker, body.GetProperty("registrationkey").GetString());
            Assert.Equal("2024", body.GetProperty("startyear").GetString());
            Assert.Equal("2024", body.GetProperty("endyear").GetString());
            var series = Assert.Single(body.GetProperty("seriesid").EnumerateArray()).GetString();
            Assert.True(series is "CUUR0000SA0" or "CES0000000001");
            var cpi = series == "CUUR0000SA0";
            Calls.Add(cpi ? "bls2-CPI" : "bls2-employment");
            if (scenario == "denied")
            {
                return new(HttpStatusCode.Unauthorized);
            }
            if (cpi && scenario == "invalid")
            {
                return Reply("not json");
            }
            var value = cpi ? "111.125" : "234";
            return Reply(JsonSerializer.Serialize(new
            {
                status = "REQUEST_SUCCEEDED",
                Results = new
                {
                    series = new[] { new
                    {
                        seriesID = cpi && scenario == "wrong" ? "WRONG" : series,
                        data = new[] { new { year = "2024", period = "M05", value } }
                            .Take(cpi && scenario == "empty" ? 0 : 1),
                    } },
                },
            }));
        }
    }

    [Theory]
    [InlineData("both")]
    [InlineData("no-bls")]
    [InlineData("no-fred")]
    [InlineData("disabled")]
    [InlineData("limited")]
    [InlineData("outage")]
    [InlineData("denied")]
    [InlineData("wrong")]
    [InlineData("empty")]
    [InlineData("invalid")]
    public async Task FirstStudyLoadsAdmittedSeriesThroughContextAndEvents(string scenario)
    {
        var token = TestContext.Current.CancellationToken;
        var store = new ResearchStore(Connection);
        await using var db = new ResearchDb(OwnerConnection);
        Assert.Equal(All, (await db.Database.SqlQueryRaw<string>("""
            SELECT id FROM news_channels WHERE enabled AND automatic AND verification='verified'
            """).ToListAsync(token)).Order(StringComparer.Ordinal));
        if (scenario == "disabled")
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE news_channels SET enabled=false WHERE id='bls2-CPI'", token);
            await DirectoryInitializer.InitializeAsync(db, Fixture.Files(), NullLogger.Instance, token);
        }
        var database = new PostgresOptions
        {
            Web = true, Credentials = new RoleProjection
            {
                Bls = scenario == "no-bls" ? null : BlsMarker,
                Fred = scenario == "no-fred" ? null : FredMarker,
            },
        };
        var options = NewsFixture.Limits;
        Assert.Equal(128, options.Sources);
        if (scenario == "limited")
        {
            options.Sources = options.ModelItems = 1;
        }
        options.CacheEnabled = true;
        var budget = new CandleBudget();
        budget.Update(256L * 1024 * 1024, 50);
        var archive = new NewsCache(store, budget, options, token);
        using var provider = new Provider(scenario);
        using var log = new ResearchJournal(new LoggerConfiguration());
        var exchange = new SimulatedMinutes();
        var history = new History(store);
        var loader = new HistoryLoader(history, exchange, null);
        var access = new HistoryAccess(history, exchange, loader, store);
        var market = new MarketMcp(new NewsSource(provider, options, archive, database),
            new MarketSource(exchange, store, history, loader), store, log);
        var start = new DateTimeOffset(2024, 6, 1, 0, 0, 0, TimeSpan.Zero);
        var form = new Conditions("BTCUSDT", "LONG", start, start.AddDays(1), 50, 500, 5, 50, 10, 10, 20);
        var run = (await store.Create("macro", JsonSerializer.SerializeToElement(form), form, _ => Task.FromResult("v"),
            owner: "owner", profile: Guid.NewGuid(), token: token)).Run!;
        run = (await store.Change(run, run with { DataVersion = "1-pin", Session = "session" }, token))!;
        async Task<string> Call(string name, object arguments)
        {
            var result = await ResearchMcp.Invoke(run.Id, run.Generation, "session", JsonSerializer.SerializeToElement(new
            {
                method = "tools/call", id = 1, @params = new { name, arguments },
            }), store, log, access, market, token);
            var text = JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<IValueHttpResult>(result).Value)
                .GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
            Assert.DoesNotContain("fixture-only-", text);
            return text;
        }

        var initial = JsonSerializer.Deserialize<JsonElement>(await Call("context", new { }));
        Assert.Equal("1", await Call("progress", new
        {
            contextHash = initial.GetProperty("contextHash"), message = ResearchContract.Confirmed,
        }));
        // Синтетически фиксируем окончание этапа рынка. Выбор и загрузку выполняют штатные обработчики.
        run = (await store.Read(run.Id, token))!;
        run = (await store.Change(run, run with { Sequence = 2, MarketDigest = "test-market" }, token))!;
        var context = JsonSerializer.Deserialize<JsonElement>(await Call("context", new { }));
        var sources = context.GetProperty("sources").Deserialize<string[]>()!;
        var expected = All.Where(id => scenario != "disabled" || id != "bls2-CPI").ToArray();
        if (scenario == "limited")
        {
            Assert.Single(sources);
            Assert.Contains(sources[0], expected);
            expected = sources;
        }
        Assert.Equal(expected, sources.Order(StringComparer.Ordinal));
        var request = new { sources, selection = context.GetProperty("selection") };
        var text = await Call("events", request);
        var model = JsonSerializer.Deserialize<JsonElement>(text);
        Assert.Equal(expected, model.GetProperty("sources").Deserialize<string[]>()!.Order(StringComparer.Ordinal));
        Assert.Empty(model.GetProperty("observations").EnumerateArray());
        var requested = expected.Where(id => id == "PAYEMS" ? scenario != "no-fred" : scenario != "no-bls").ToArray();
        Assert.Equal(requested, provider.Calls.Order(StringComparer.Ordinal));
        Assert.Equal(text, await Call("events", request));
        Assert.Equal(requested, provider.Calls.Order(StringComparer.Ordinal));

        var report = Assert.IsType<NewsRow>(await store.News(run.Id, token));
        Assert.DoesNotContain("fixture-only-", report.Report);
        Assert.DoesNotContain("fixture-only-", report.Evidence);
        var results = MarketMcp.ReadReport(report).Acquisition!;
        var active = await store.SelectNewsAsync(form.Symbol, token);
        foreach (var id in expected)
        {
            var status = Assert.Single(results, x => x.Source == id).Status;
            if (!requested.Contains(id))
            {
                Assert.Contains("ключ", status);
            }
            var current = active.Channels.Single(x => x.Id == id);
            var day = (await archive.RangeAsync(active, current, 0, long.MaxValue, token))!;
            var failed = !requested.Contains(id) || id == "PAYEMS" && scenario == "outage" ||
                id != "PAYEMS" && scenario == "denied" || id == "bls2-CPI" && scenario is "wrong" or "empty" or "invalid";
            if (failed)
            {
                Assert.Empty(day.Versions);
                continue;
            }
            var item = Assert.Single(day.Versions).Item;
            Assert.Null(item.Published);
            Assert.DoesNotContain("fixture-only-", item.Text);
            var measurement = Assert.IsType<Publication.Measurement>(item.Observation);
            Assert.Equal(id switch
            {
                "PAYEMS" => "PAYEMS", "bls2-CPI" => "CUUR0000SA0", _ => "CES0000000001",
            }, measurement.Series);
            Assert.Equal(id == "bls2-CPI" ? 111.125m : 234m, measurement.Value);
            Assert.Equal(new DateOnly(2024, 5, 1), measurement.Period);
            Assert.Equal(id == "bls2-CPI" ? "index 1982-84=100" : "thousands of persons", measurement.Unit);
            if (id == "PAYEMS")
            {
                Assert.Equal(new DateOnly(2024, 6, 1), measurement.Vintage);
            }
        }
    }
}
