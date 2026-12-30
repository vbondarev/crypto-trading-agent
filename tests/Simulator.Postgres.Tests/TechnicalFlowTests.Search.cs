using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Simulator.Application.Storage.ResearchInstructions;
using Simulator.Application.Studies;
using Simulator.Contracts.Diagnostics;
using Simulator.Contracts.Studies;
using Simulator.DatabaseHosting.Extensions;
using Simulator.Hosting.Extensions;
using Simulator.WebApi.Controllers;
using Simulator.WebApi.Extensions;
using Simulator.WebApi.Integrations;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed partial class TechnicalFlowTests
{
    private sealed class ControlledSearch : HttpMessageHandler
    {
        internal readonly ConcurrentQueue<JsonElement> Requests = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath != "/search")
            {
                return Reply(new { owner = "owner", url = "about:blank", code = "TEST" });
            }
            var input = await request.Content!.ReadFromJsonAsync<SearchTurn>(token);
            var context = JsonSerializer.Deserialize<JsonElement>(input!.Context);
            Requests.Enqueue(context);
            if (input.Instructions == SearchModel.Analyst)
            {
                return Reply(Enumerable.Range(0, 5).Select(i => new Proposal("a" + i, "b", "c", "d", "e", "f")).ToArray());
            }
            var assignment = context.GetProperty("assignment");
            var name = assignment.GetProperty("proposal").GetProperty("title").GetString();
            var turn = assignment.GetProperty("turn").GetInt32();
            var n = name == "a1" ? 11 : name == "a0" ? 1 : 0;
            if (turn >= n)
            {
                return Reply(new { stop = "stop " + name });
            }
            return Reply(new
            {
                comparison = "baseline",
                candidate = new
                {
                    name, scale = "M15", window = 5, filter = true, period = 2, multiplier = 1, trend = 0, step = 0.0001,
                    options = new { nextOpen = true, takeProfit = name == "a0" ? 0.01 : 0.011 + turn * 0.001, stop = 0.02, exit = "fixed", stopBasis = "anchor_additive" },
                    signals = new
                    {
                        mode = "UnionCloses",
                        entry = new
                        {
                            groups = new[] { new[] { new
                            {
                                left = new { spec = new { kind = "Candle", intervalMinutes = 1 } },
                                @operator = "GreaterThan", right = new { spec = new { kind = "Constant", constant = 1 } },
                            } } },
                        },
                    },
                },
            });
        }

        private static HttpResponseMessage Reply(object data) => new(HttpStatusCode.OK) { Content = JsonContent.Create(data) };
    }

    private static async Task Evidence(string directory, Conditions form, CancellationToken token)
    {
        var path = Directory.CreateDirectory(Path.Combine(directory, form.Symbol, form.Side)).FullName;
        var start = form.Start.AddMinutes(-60);
        var scenario = new Scenario("synthetic", "v1", form.Symbol, form.Side, start, form.End, form.Capital,
            0.0001m, 0.0002m, 0.0001m, 0, 0, 0, 0, 1, 0.001m, 0.1m, 0.005m, 0.1m, 0.2m, 0.3m, 0.4m, 0, false, null, null);
        async Task<object> FileFor(string name, object value)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
            await File.WriteAllBytesAsync(Path.Combine(path, name), bytes, token);
            return new { path = name, sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)) };
        }

        await FileFor("scenario.json", scenario);
        var bars = Enumerable.Range(-1, 121).Select(i => new long[]
            { start.AddMinutes(i).ToUnixTimeMilliseconds(), 100, 105, 100, 100, 10, 1000 }).ToArray();
        var instrument = new
        {
            symbol = form.Symbol, contractType = "LinearPerpetual", settleCoin = "USDT", fundingInterval = 480,
            priceFilter = new { tickSize = "0.001" }, lotSizeFilter = new { qtyStep = "0.001", minOrderQty = "0.001" },
        };
        var file = await FileFor("bars.json", bars);
        await FileFor("manifest.json", new
        {
            market = instrument,
            period = new { start_ms = start.ToUnixTimeMilliseconds(), end_ms = form.End.ToUnixTimeMilliseconds() },
            data = new
            {
                source_interval_minutes = 1, minute_start_ms = start.AddMinutes(-1).ToUnixTimeMilliseconds(),
                instrument = await FileFor("contract.json", new[] { instrument }), trade = new[] { file },
                mark = new[] { file }, funding = Array.Empty<object>(), warm = new { },
            },
        });
    }

    [Fact]
    public async Task OneThenTwoAccumulateAcrossServerCommands()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Path.GetDirectoryName(Fixture.Settings)!;
        var start = new DateTimeOffset(2025, 1, 20, 10, 0, 0, TimeSpan.FromHours(3));
        var form = new Conditions("ATOMUSDT", "LONG", start, start.AddHours(1), 100, 10000, 1, 0, 1, 10, 20);
        await Evidence(root, form, token);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var services = builder.Services;
        services.AddStorage(_ => Connection);
        services.AddHttpPresentation<ResearchController>();
        services.AddScoped<ResearchService>();
        services.AddSingleton<IInstructions>(new UnavailableInstructions());
        services.AddSingleton(_ => new ResearchJournal(new LoggerConfiguration()));
        services.AddSingleton<DeliveryReceipts>();
        services.AddSingleton(Options(5));
        services.AddSingleton(new SearchSettings { Parallelism = 3, EvidenceDirectory = root });
        var veles = new ControlledVeles();
        services.AddHttpClient("veles").ConfigurePrimaryHttpMessageHandler(() => veles);
        services.AddSingleton(sp => new VelesAccess(sp.GetRequiredService<BrowserSessions>(), root));
        services.AddSingleton<VelesReader>();
        services.AddSingleton<SearchFlow>();
        services.AddSingleton<SearchModel>();
        services.AddSingleton<SearchSimulation>();
        services.AddSingleton(sp => new BrowserSessions(sp.GetRequiredService<IHttpClientFactory>(), true));
        var replies = new ControlledSearch();
        services.AddHttpClient("coordinator", c => c.BaseAddress = new Uri("http://localhost"))
            .ConfigurePrimaryHttpMessageHandler(() => replies);
        await using var app = builder.Build();
        app.UseResearchAccess();
        app.MapPost("/api/v1/auth/{action}", (string action, HttpContext context, BrowserSessions sessions) =>
            sessions.Exchange(context, action));
        app.MapControllers();
        await app.StartAsync(token);
        using var browser = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        browser.DefaultRequestHeaders.Add("Origin", app.Urls.Single());
        browser.DefaultRequestHeaders.Add("X-Research-Auth", "1");
        var login = await browser.PostAsync("/api/v1/auth/begin", null, token);
        var attempt = (await login.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("attempt");
        browser.DefaultRequestHeaders.Add("X-Research-Attempt", attempt.GetString());
        (await browser.PostAsync("/api/v1/auth/poll", null, token)).EnsureSuccessStatusCode();

        var session = app.Services.GetRequiredService<BrowserSessions>();
        var profile = Guid.Parse(session.Groups("owner").Single());
        var store = Stores().Research;
        var run = (await store.Create("search", JsonSerializer.SerializeToElement(form), form, _ => Task.FromResult("v"),
            owner: "owner", profile: profile, token: token)).Run!;
        run = (await store.Change(run, run with
        {
            SearchState = "{}", State = ResearchStatus.Analysis, Probe = false, Conclusion = "context",
            Statistics = new("id", 1, 1, "key", "accepted") { Verdict = "directions" },
        }, token))!;
        var endpoint = "/api/v1/research/" + run.Id + "/search";
        var flow = app.Services.GetRequiredService<SearchFlow>();
        async Task Drain()
        {
            run = (await store.Read(run.Id, token))!;
            for (var i = 0; i < 40 && run.Active; i++)
            {
                var next = await flow.Step(run, token);
                run = (await store.Change(run, next, token))!;
            }
            Assert.False(run.Active);
        }
        await Drain();
        Assert.NotNull(SearchBoard.Read(run.SearchState!).Gap);
        Assert.Empty(replies.Requests);
        await ControlledVeles.Bind(root, profile, token);
        (await browser.PostAsJsonAsync(endpoint, Array.Empty<Guid>(), token)).EnsureSuccessStatusCode();
        await Drain();
        Assert.Equal(1, veles.Calls);
        var jobs = SearchBoard.Read(run.SearchState!).Jobs;
        Assert.Equal(5, jobs.Length);
        Assert.Single(replies.Requests);
        var first = new[] { jobs[0].Id };
        (await browser.PostAsJsonAsync(endpoint, first, token)).EnsureSuccessStatusCode();
        (await browser.PostAsJsonAsync(endpoint, first, token)).EnsureSuccessStatusCode();
        await Drain();
        var old = await browser.GetFromJsonAsync<JsonElement>(endpoint, token);
        Assert.Equal(1, old.GetProperty("jobs")[0].GetProperty("count").GetInt32());
        using var archive = await browser.PostAsJsonAsync(endpoint + "/veles", new VelesQuery("statistics", 42), token);
        archive.EnsureSuccessStatusCode();
        var external = await archive.Content.ReadAsStringAsync(token);
        Assert.Contains("881177", external);
        Assert.DoesNotContain("PRIVATE", external);
        veles.Max = 30;
        var next = new[] { jobs[1].Id, jobs[2].Id };
        (await browser.PostAsJsonAsync(endpoint, next, token)).EnsureSuccessStatusCode();
        await Drain();
        var result = await browser.GetFromJsonAsync<JsonElement>(endpoint, token);
        Assert.Equal(new[] { 1, 11, 0, 0, 0 }, result.GetProperty("jobs").EnumerateArray().Select(j => j.GetProperty("count").GetInt32()));
        Assert.Equal(4, result.GetProperty("ranking").GetArrayLength());
        Assert.Equal(jobs[1].Id, result.GetProperty("ranking")[0].GetProperty("agent").GetGuid());
        Assert.Equal(old.GetProperty("ranking")[0].GetProperty("attempt").GetGuid(),
            result.GetProperty("ranking")[3].GetProperty("attempt").GetGuid());
        Assert.All(replies.Requests, c => Assert.Equal("context", c.GetProperty("conclusion").GetString()));
        Assert.Equal("stop a2", result.GetProperty("jobs")[2].GetProperty("reason").GetString());
        Assert.Equal(16, replies.Requests.Count);
        veles.Denied = true;
        using var revoked = await browser.PostAsJsonAsync(endpoint + "/veles", new VelesQuery("statistics", 42), token);
        Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
        var retained = await browser.GetFromJsonAsync<JsonElement>(endpoint, token);
        Assert.Equal(4, retained.GetProperty("ranking").GetArrayLength());
        Assert.DoesNotContain("881177", retained.GetRawText());
        Assert.All(replies.Requests, input =>
        {
            Assert.DoesNotContain("881177", input.GetRawText());
            Assert.DoesNotContain("PRIVATE", input.GetRawText());
            Assert.Equal(100, input.GetProperty("veles").GetProperty("rules")[1].GetProperty("maximum").GetInt32());
        });
    }
}
