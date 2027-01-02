using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Simulator.Persistence.Database;
using Simulator.Core.Replay;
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
using Simulator.DatabaseHosting.Configuration;
using Simulator.DatabaseHosting.Extensions;
using Simulator.WebApi.Background;
using Simulator.WebApi.Configuration;
using Simulator.Hosting.Extensions;
using Simulator.WebApi.Controllers;
using Simulator.WebApi.Extensions;
using Simulator.WebApi.Integrations;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed partial class TechnicalFlowTests
{
    private sealed class DenyNetwork(ConcurrentQueue<string> attempts) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            attempts.Enqueue(request.RequestUri!.Host);
            throw new InvalidOperationException("Внешний вызов в автономном подборе.");
        }
    }

    private sealed class ControlledSearch(int count) : HttpMessageHandler
    {
        internal TaskCompletionSource? Hold;
        internal string Account = "owner";
        internal readonly ConcurrentQueue<JsonElement> Requests = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath.StartsWith("/sessions/", StringComparison.Ordinal))
            {
                return Reply(new CoordinatorState(CoordinatorStatus.Done));
            }
            if (request.RequestUri.AbsolutePath != "/search")
            {
                return Reply(new { owner = Account, url = "about:blank", code = "TEST" });
            }
            var input = await request.Content!.ReadFromJsonAsync<SearchTurn>(token);
            var context = JsonSerializer.Deserialize<JsonElement>(input!.Context);
            Requests.Enqueue(context);
            if (input.Instructions == SearchModel.Analyst)
            {
                return Reply(Enumerable.Range(0, count).Select(i => new Proposal("a" + i, "b", "c", "d", "e", "f")).ToArray());
            }
            if (Hold != null)
            {
                await Hold.Task.WaitAsync(token);
            }
            var assignment = context.GetProperty("assignment");
            var name = assignment.GetProperty("proposal").GetProperty("title").GetString();
            var turn = assignment.GetProperty("turn").GetInt32();
            var n = name == "a4" ? 3 : name == "a3" ? 4 : name == "a1" ? 11 : name == "a0" ? 1 : 0;
            if (turn >= n)
            {
                return Reply(new { stop = "stop " + name });
            }
            return Reply(new
            {
                comparison = "baseline",
                candidate = new
                {
                    name, scale = "M15", window = name == "a3" && turn >= 2 ? 3 : 5,
                    filter = name != "a3" || turn % 2 == 0, period = 2, multiplier = 1, trend = name == "a3" ? 1 : 0, step = 0.0001,
                    options = new
                    {
                        grid = name != "a4" ? null : turn switch
                        {
                            0 => new GridOptions([0], [1]),
                            1 => new GridOptions([0, 0.1], [0.1, 0.4], "CUSTOM"),
                            _ => new GridOptions([0, 0.1], [0.25, 0.75], "UNKNOWN"),
                        },
                        nextOpen = true, takeProfit = name is "a0" or "a3" or "a4" ? 0.01 : 0.011 + turn * 0.001, stop = 0.02, exit = "fixed", stopBasis = "anchor_additive",
                    },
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

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task CancelFive(int parallelism) => await Exercise(false, 5, parallelism);

    [Fact]
    public async Task OneThenTwoAccumulateAcrossServerCommands()
    {
        var baseline = await Exercise(false, 5);
        // Канонические карточки и места на синтетической истории 8aba1ac, без случайных ID.
        Assert.Equal("9F6E3816FDB980D200F7D0CCBA73CB36F638AB648E177156C62B6A40B135EC49",
            Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(baseline))));
        await using var independent = new TechnicalFlowTests();
        await independent.InitializeAsync();
        Assert.Equal(baseline, await independent.Exercise(true, 5));
    }

    [Fact]
    public async Task ThreeProposals() => await Exercise(false, 3);

    private async Task<string> Exercise(bool inspect, int count, int? cancelAt = null)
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
        services.AddSingleton(new SearchSettings { Parallelism = cancelAt ?? 3, EvidenceDirectory = root });
        var outgoing = new ConcurrentQueue<string>();
        services.ConfigureHttpClientDefaults(client => client.ConfigurePrimaryHttpMessageHandler(() => new DenyNetwork(outgoing)));
        services.AddSingleton<SearchFlow>();
        services.AddSingleton<SearchModel>();
        services.AddSingleton<SearchSimulation>();
        services.AddSingleton(sp => new BrowserSessions(sp.GetRequiredService<IHttpClientFactory>(), true));
        services.AddSingleton(new StorageOptions { Simulated = true });
        services.AddMarketData();
        services.AddSingleton<CoordinatorClient>();
        services.AddSingleton(new ResearchWorkerOptions { Poll = TimeSpan.FromMilliseconds(20) });
        services.AddSingleton<ResearchWorker>();
        var replies = new ControlledSearch(count);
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
            Sequence = 2, Session = "session", MarketDigest = "market", NewsDigest = "news", TechnicalDigest = "technical",
            State = ResearchStatus.Analysis, Probe = false, Conclusion = "context",
            Statistics = new("id", 1, 1, "key", "accepted", "digest", "{}") { Verdict = "directions" },
        }, token))!;
        if (inspect)
        {
            var stale = VelesSnapshot.Create(run.Id, form.Symbol, [new("RSI", 2, 3, ["CLOSE"])], ["PRIVATE"],
                [new("SIMPLE", "count", true, 10)]);
            var waiting = new SearchBoard([]) { AwaitingAnalyst = true, Catalog = stale,
                CatalogKey = stale.Fingerprint, SnapshotTime = stale.Retrieved, Gap = "Сервисное подключение Veles не настроено" };
            run = (await store.Change(run, run.Finish(ResearchStatus.MarketReady) with { SearchState = waiting.Encode(), Session = null, Action = waiting.Gap }, token))!;
        }
        var endpoint = "/api/v1/research/" + run.Id + "/search";
        if (inspect)
        {
            var archive = await browser.GetFromJsonAsync<JsonElement>(endpoint, token);
            Assert.Equal("Продолжить подбор по локальным правилам", archive.GetProperty("gap").GetString());
            Assert.Equal(Research.ContinueSearch, archive.GetProperty("action").GetString());
            var metadata = archive.GetProperty("catalog");
            Assert.Equal("Veles MCP · list_bot_conditions", metadata.GetProperty("source").GetString());
            Assert.Equal("docs/platforms/veles.md · 2026-10-15 · §1.1 V-01 · Полный список настроек бота",
                metadata.GetProperty("documents").GetString());
            var summary = await browser.GetFromJsonAsync<JsonElement>("/api/v1/research/" + run.Id, token);
            Assert.Equal(Research.ContinueSearch, summary.GetProperty("action").GetString());
            (await browser.PostAsJsonAsync(endpoint, Array.Empty<Guid>(), token)).EnsureSuccessStatusCode();
        }
        using var worker = app.Services.GetRequiredService<ResearchWorker>();
        await worker.StartAsync(token);
        async Task Drain()
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            while ((run = (await store.Read(run.Id, timeout.Token))!).Active)
            {
                await Task.Delay(20, timeout.Token);
            }
            Assert.Equal(ResearchStatus.MarketReady, run.State);
        }
        await Drain();
        Assert.Null(SearchBoard.Read(run.SearchState!).Gap);
        var jobs = SearchBoard.Read(run.SearchState!).Jobs;
        Assert.Equal(count, jobs.Length);
        Assert.Single(replies.Requests);
        if (cancelAt is int parallelism)
        {
            replies.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            (await browser.PostAsJsonAsync(endpoint, jobs.Select(j => j.Id).ToArray(), token)).EnsureSuccessStatusCode();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            while (replies.Requests.Count < parallelism + 1)
            {
                await Task.Delay(20, timeout.Token);
            }
            var active = SearchBoard.Read((await store.Read(run.Id, token))!.SearchState!).Jobs;
            Assert.Equal(parallelism, active.Count(j => j.Phase == SearchPhase.Running));
            Assert.Equal(5 - parallelism, active.Count(j => j.Phase == SearchPhase.Queued));
            (await browser.PostAsync("/api/v1/research/" + run.Id + "/cancel", null, token)).EnsureSuccessStatusCode();
            replies.Hold.SetResult();
            await Drain();
            Assert.All(SearchBoard.Read(run.SearchState!).Jobs, j => Assert.Equal(SearchPhase.Cancelled, j.Phase));
            Assert.Equal(parallelism + 1, replies.Requests.Count);
            await worker.StopAsync(token);
            return "";
        }
        var first = new[] { jobs[0].Id };
        (await browser.PostAsJsonAsync(endpoint, first, token)).EnsureSuccessStatusCode();
        (await browser.PostAsJsonAsync(endpoint, first, token)).EnsureSuccessStatusCode();
        await Drain();
        var old = await browser.GetFromJsonAsync<JsonElement>(endpoint, token);
        Assert.Equal(1, old.GetProperty("jobs")[0].GetProperty("count").GetInt32());
        if (count == 3)
        {
            // Воспроизводим сохранённую заявку и аренду на момент падения процесса после сборки.
            var card = old.GetProperty("jobs")[0].GetProperty("passed")[0].GetProperty("card");
            var id = card.GetProperty("attempt").GetGuid();
            var board = SearchBoard.Read(run.SearchState!);
            var pending = card.GetProperty("configuration").GetString();
            board.Jobs[0] = jobs[0] with { Phase = SearchPhase.Running, Pending = pending, Comparison = "baseline" };
            await using var admin = new ResearchDb(OwnerConnection);
            await admin.StrategyAttempts.Where(a => a.Id == id).ExecuteUpdateAsync(set => set
                .SetProperty(a => a.Completed, false).SetProperty(a => a.FinishedAt, (DateTime?)null)
                .SetProperty(a => a.Outcome, (string?)null), token);
            var flow = app.Services.GetRequiredService<SearchFlow>();
            var waiting = await flow.Step(run with { SearchState = board.Encode(), Active = true }, token);
            var held = SearchBoard.Read(waiting.SearchState!);
            Assert.Equal(pending, held.Jobs[0].Pending);
            Assert.Equal(0, held.Jobs[0].Turn);
            Assert.NotNull(held.Jobs[0].RetryReservationAt);
            Assert.Equal(SearchPhase.Cancelled, held.Cancel().Jobs[0].Phase);
            Assert.Equal(1, await admin.StrategyAttempts.CountAsync(token));
            await admin.StrategyAttempts.Where(a => a.Id == id)
                .ExecuteUpdateAsync(set => set.SetProperty(a => a.ExpiresAt, a => a.StartedAt), token);
            held.Jobs[0] = held.Jobs[0] with { RetryReservationAt = DateTimeOffset.UnixEpoch };
            var resumed = await flow.Step(waiting with { SearchState = held.Encode() }, token);
            var done = SearchBoard.Read(resumed.SearchState!).Jobs[0];
            Assert.Null(done.Pending);
            Assert.Equal(1, done.Turn);
            Assert.Equal(1, await admin.StrategyAttempts.CountAsync(a => a.Completed, token));
            Assert.Equal(2, await admin.StrategyAttempts.CountAsync(token));
            old = await browser.GetFromJsonAsync<JsonElement>(endpoint, token);
            Assert.Equal(1, old.GetProperty("jobs")[0].GetProperty("count").GetInt32());
        }
        foreach (var route in new[] { "/veles", "/veles/current" })
        {
            using var removed = await browser.PostAsJsonAsync(endpoint + route, new { }, token);
            Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
        }
        await worker.StopAsync(token);
        using var restarted = ActivatorUtilities.CreateInstance<ResearchWorker>(app.Services);
        await restarted.StartAsync(token);
        var scenarioPath = Path.Combine(root, form.Symbol, form.Side, "scenario.json");
        var source = await File.ReadAllTextAsync(scenarioPath, token);
        if (count == 5)
        {
            await File.WriteAllTextAsync(scenarioPath, source.Replace("v1", "v2", StringComparison.Ordinal), token);
        }
        var next = new[] { jobs[1].Id, jobs[2].Id };
        (await browser.PostAsJsonAsync(endpoint, next, token)).EnsureSuccessStatusCode();
        await Drain();
        if (count == 5)
        {
            var paused = SearchBoard.Read(run.SearchState!);
            Assert.NotNull(paused.Gap);
            Assert.Equal(SearchPhase.Waiting, paused.Jobs[1].Phase);
            Assert.Equal(SearchPhase.Done, paused.Jobs[2].Phase);
            await File.WriteAllTextAsync(scenarioPath, source, token);
            (await browser.PostAsJsonAsync(endpoint, Array.Empty<Guid>(), token)).EnsureSuccessStatusCode();
            await Drain();
        }
        var result = await browser.GetFromJsonAsync<JsonElement>(endpoint, token);
        Assert.Equal(new[] { 1, 11, 0, 0, 0 }.Take(count), result.GetProperty("jobs").EnumerateArray().Select(j => j.GetProperty("count").GetInt32()));
        Assert.Equal(4, result.GetProperty("ranking").GetArrayLength());
        Assert.Equal(jobs[1].Id, result.GetProperty("ranking")[0].GetProperty("agent").GetGuid());
        Assert.Equal(old.GetProperty("ranking")[0].GetProperty("attempt").GetGuid(),
            result.GetProperty("ranking")[3].GetProperty("attempt").GetGuid());
        Assert.All(replies.Requests, c => Assert.Equal("context", c.GetProperty("conclusion").GetString()));
        Assert.Equal("stop a2", result.GetProperty("jobs")[2].GetProperty("reason").GetString());
        Assert.Equal(16, replies.Requests.Count);
        if (count == 5)
        {
            (await browser.PostAsJsonAsync(endpoint, new[] { jobs[3].Id }, token)).EnsureSuccessStatusCode();
            await Drain();
            var comparison = SearchBoard.Read(run.SearchState!).Jobs[3];
            Assert.Equal("stop a3", comparison.Reason);
            var variants = replies.Requests.Last().GetProperty("assignment").GetProperty("results");
            Assert.Equal(4, variants.GetArrayLength());
            var settings = variants.EnumerateArray().Select(v =>
                JsonSerializer.Deserialize<StrategyTrial>(v.GetProperty("configuration").GetString()!, SearchSimulation.Json)!);
            Assert.Equal(new[] { (3, false), (3, true), (5, false), (5, true) },
                settings.Select(v => (v.Window, v.Filter)).Order());
            (await browser.PostAsJsonAsync(endpoint, new[] { jobs[4].Id }, token)).EnsureSuccessStatusCode();
            await Drain();
            var last = SearchBoard.Read(run.SearchState!).Jobs[4];
            Assert.Equal("stop a4", last.Reason);
            Assert.True(last.Offered);
            Assert.Contains("Неизвестный режим сетки", last.Exclusion);
            await using var db = new ResearchDb(OwnerConnection);
            Assert.Equal(16, await db.StrategyAttempts.CountAsync(token));
            Assert.Equal(16, await db.StrategyVersions.CountAsync(v => v.Built, token));
            Assert.Equal(16, await db.StrategyAttempts.CountAsync(a => a.Completed, token));
        }
        await restarted.StopAsync(token);
        foreach (var account in new[] { "owner", "other" })
        {
            replies.Account = account;
            using var second = new HttpClient { BaseAddress = browser.BaseAddress };
            second.DefaultRequestHeaders.Add("Origin", app.Urls.Single());
            second.DefaultRequestHeaders.Add("X-Research-Auth", "1");
            using var otherLogin = await second.PostAsync("/api/v1/auth/begin", null, token);
            var other = (await otherLogin.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("attempt");
            second.DefaultRequestHeaders.Add("X-Research-Attempt", other.GetString());
            (await second.PostAsync("/api/v1/auth/poll", null, token)).EnsureSuccessStatusCode();
            using var denied = await second.GetAsync(endpoint, token);
            if (account != "owner")
            {
                using var change = await second.PostAsJsonAsync(endpoint, first, token);
                Assert.Equal(HttpStatusCode.NotFound, change.StatusCode);
            }
            Assert.Equal(account == "owner" ? HttpStatusCode.OK : HttpStatusCode.NotFound, denied.StatusCode);
        }
        replies.Account = "owner";
        if (inspect)
        {
            var damaged = SearchBoard.Read(run.SearchState!) with { Catalog = null, LocalRules = null, Gap = null };
            var active = (await store.Change(run, run with
            {
                Active = true, Finished = null, State = ResearchStatus.Analysis,
            }, token))!;
            run = (await store.Change(active, active.Finish(ResearchStatus.MarketReady) with { SearchState = damaged.Encode() }, token))!;
            var broken = await browser.GetFromJsonAsync<JsonElement>(endpoint, token);
            Assert.True(broken.GetProperty("unavailable").GetBoolean());
            Assert.Equal(SearchBoard.MissingRules, broken.GetProperty("gap").GetString());
            Assert.Equal(4, broken.GetProperty("ranking").GetArrayLength());
            using var refused = await browser.PostAsJsonAsync(endpoint, first, token);
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal(run.Version, (await store.Read(run.Id, token))!.Version);
        }
        Assert.Empty(outgoing);
        var retained = await browser.GetFromJsonAsync<JsonElement>(endpoint, token);
        Assert.Equal(4, retained.GetProperty("ranking").GetArrayLength());
        Assert.DoesNotContain("881177", retained.GetRawText());
        Assert.All(replies.Requests, input =>
        {
            Assert.DoesNotContain("881177", input.GetRawText());
            Assert.DoesNotContain("PRIVATE", input.GetRawText());
            Assert.Equal(100, input.GetProperty("localRules").GetProperty("rules")[1].GetProperty("maximum").GetInt32());
        });
        // Сопоставляем по настройкам и месту, исключая случайные ключи двух изолированных БД.
        var cards = result.GetProperty("jobs").EnumerateArray().SelectMany(j => j.GetProperty("passed").EnumerateArray())
            .Select(p => p.GetProperty("card").Deserialize<SearchResult>(SearchSimulation.Json)!)
            .ToDictionary(c => c.Attempt);
        Assert.All(cards.Values, c => Assert.Equal("local-1", c.RulesVersion));
        return JsonSerializer.Serialize(new
        {
            jobs = result.GetProperty("jobs").EnumerateArray().Select(j => new
            {
                proposal = j.GetProperty("proposal"), reason = j.GetProperty("reason"), count = j.GetProperty("count"),
            }),
            local = cards.Values.OrderBy(c => c.Configuration, StringComparer.Ordinal)
                .Select(c => c with { Attempt = default, Agent = default, Version = default, RulesVersion = null }),
            ranking = result.GetProperty("ranking").EnumerateArray().Select(r => new
            {
                rank = r.GetProperty("rank"), cards[r.GetProperty("attempt").GetGuid()].Configuration,
            }),
        });
    }
}
