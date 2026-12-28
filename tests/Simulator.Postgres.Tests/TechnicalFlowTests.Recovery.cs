using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Simulator.Application.Storage.Repositories;
using Simulator.Application.Storage.ResearchInstructions;
using Simulator.Application.Studies;
using Simulator.Contracts.Diagnostics;
using Simulator.Contracts.Studies;
using Simulator.DatabaseHosting.Extensions;
using Simulator.WebApi.Integrations;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed partial class TechnicalFlowTests
{
    private sealed class RestartedService : HttpMessageHandler, IHttpClientFactory, IInstructions
    {
        public int Launches { get; private set; }

        public HttpClient CreateClient(string name) => new(this, false) { BaseAddress = new Uri("http://localhost/") };

        public Task<string> Pin(CancellationToken token = default) => throw new NotSupportedException();

        public Task<string> ReadAsync(string hash, CancellationToken token) => Task.FromResult("bundle");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath.StartsWith("/profiles/", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { owner = "owner", url = "about:blank", code = "TEST" }),
                });
            }
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal("?confirmed=False", request.RequestUri.Query);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
            Assert.Equal(HttpMethod.Post, request.Method);
            Launches++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new CoordinatorState(CoordinatorStatus.Running)),
            });
        }
    }

    private static async Task<Research> Restart(Research before, TestStores store, ResearchJournal log, CancellationToken token)
    {
        using var service = new RestartedService();
        var sessions = new BrowserSessions(service, true);
        var http = new DefaultHttpContext { RequestAborted = token };
        http.Request.Host = new HostString("localhost", 8888);
        http.Request.Scheme = "http";
        http.Request.Headers.Origin = "http://localhost:8888";
        http.Request.Headers["X-Research-Auth"] = "1";
        var begin = Assert.IsAssignableFrom<IValueHttpResult>(await sessions.Exchange(http, "begin"));
        http.Request.Headers.Cookie = http.Response.Headers.SetCookie.Single()!.Split(';')[0];
        http.Request.Headers["X-Research-Attempt"] = JsonSerializer.SerializeToElement(begin.Value).GetProperty("attempt").GetString();
        Assert.Equal(200, Assert.IsAssignableFrom<IStatusCodeHttpResult>(await sessions.Exchange(http, "poll")).StatusCode);

        await using var scope = store.CreateScope();
        var journal = scope.ServiceProvider.GetRequiredService<ScopedOperation<IResearchJournal>>();
        var coordinator = new CoordinatorClient(sessions, journal, service, service, log);
        var lost = await coordinator.Poll(before, token);
        Assert.Equal(ResearchStatus.Recovery, lost.State);
        Assert.False(lost.ContextRead);
        Assert.Equal(before.Generation + 1, lost.Generation);
        Assert.NotEqual(before.Session, lost.Session);
        Assert.Equal((before.Stage, before.Done, before.Total, before.Action), (lost.Stage, lost.Done, lost.Total, lost.Action));
        var pending = (await store.Research.Change(before, lost, token))!;
        var started = await coordinator.Poll(pending, token);
        Assert.Equal(1, service.Launches);
        Assert.Equal(ResearchStatus.Analysis, started.State);
        Assert.False(started.ContextRead);
        Assert.Equal(before.Statistics?.Id, started.Statistics?.Id);
        Assert.Equal(before.Statistics?.Attempt, started.Statistics?.Attempt);
        var resumed = (await store.Research.Change(pending, started, token))!;
        Assert.Null(await store.Research.Change(before, before with { Action = "late" }, token));
        return resumed;
    }

    private sealed class ReadFault(IResearchReports reports, Func<CancellationToken, Task<string?>> read) : IResearchReports
    {
        public Task<string?> Technical(string id, string digest, CancellationToken token) => read(token);
        public Task<Research?> Change(Research expected, Research next, CancellationToken token = default) =>
            reports.Change(expected, next, token);
        public Task<Research?> Read(string? id = null, CancellationToken token = default) => reports.Read(id, token);
        public Task<(string Owner, Guid Profile)?> Access(string id, CancellationToken token = default) => reports.Access(id, token);
        public Task<List<Research>> ActiveRuns(CancellationToken token = default) => reports.ActiveRuns(token);
        public Task<bool> AcceptTechnical(Research expected, string json, CancellationToken token) =>
            reports.AcceptTechnical(expected, json, token);
        public Task<string?> Snapshot(string id, string owner, CancellationToken token = default) => reports.Snapshot(id, owner, token);
        public Task<string?> Calculation(string id, CancellationToken token = default) => reports.Calculation(id, token);
        public Task<string?> SaveCalculationAsync(Research expected, string json, CancellationToken token = default) =>
            reports.SaveCalculationAsync(expected, json, token);
        public Task<bool> AcceptMarket(Research expected, string digest, MarketAnalysis.Report report, CancellationToken token = default) =>
            reports.AcceptMarket(expected, digest, report, token);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeliveryAndCancellationKeepThePersistedAttempt(bool cancelStudy)
    {
        var token = TestContext.Current.CancellationToken;
        var store = Stores();
        using var log = new ResearchJournal(new LoggerConfiguration());
        var exchange = new SimulatedMinutes();
        var loader = store.Loader(exchange, null);
        var access = new HistoryAccess(store.Reader, store.Pages, exchange, loader, store.Research);
        var source = new MarketSource(exchange, store.Market, store.Reader, loader);
        var options = Options(5);
        var start = DateTimeOffset.UnixEpoch.AddDays(65);
        var form = new Conditions("ATOMUSDT", "LONG", start, start.AddHours(6), 50, 500, 5, 50, 10, 10, 20);
        var created = (await store.Research.Create("fault", JsonSerializer.SerializeToElement(1), form, _ => Task.FromResult("v"),
            owner: "owner", profile: Guid.NewGuid(), token: token)).Run!;
        var ready = ComparisonPolicy.Pin(created with
        {
            DataVersion = "1-pin", MarketDigest = "market", NewsDigest = "events", TechnicalDigest = "technical", Conclusion = "accepted",
        }, options, DateTimeOffset.UtcNow);
        var run = (await store.Research.Change(created, ready with { Sequence = 2, Session = "session", ContextRead = true }, token))!;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        var faulty = new ReadFault(store.Research, async ct =>
        {
            if (Interlocked.Increment(ref reads) == 1)
            {
                started.SetResult();
                await release.Task.WaitAsync(ct);
            }
            throw new TimeoutException();
        });
        var mcp = new MarketMcp(new NewsSource(null, NewsFixture.Limits), source, faulty, store.News, log, options);

        async Task<JsonElement> Call(object arguments, CancellationToken ct)
        {
            var reply = await ResearchMcp.Invoke(run.Id, 1, "session", JsonSerializer.SerializeToElement(new
            {
                method = "tools/call", id = 1, @params = new { name = "statistics", arguments },
            }), store.Research, store.News, log, access, mcp, ct);
            var body = JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<IValueHttpResult>(reply).Value);
            return body.TryGetProperty("error", out var error) ? error :
                JsonSerializer.Deserialize<JsonElement>(body.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!);
        }

        using var delivery = CancellationTokenSource.CreateLinkedTokenSource(token);
        var first = Call(new { }, delivery.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
        var pending = (await Stores().Research.Read(run.Id, token))!;
        var id = pending.Statistics!.Id;
        Assert.Equal("running", pending.Statistics.State);
        if (cancelStudy)
        {
            var stopping = (await store.Research.Change(pending, pending with { Cancelling = true }, token))!;
            release.SetResult();
            Assert.Equal("statistics", (await first).GetProperty("message").GetString());
            var unchanged = (await Stores().Research.Read(run.Id, token))!;
            Assert.Equal(stopping.Version, unchanged.Version);
            Assert.True(unchanged.Cancelling);
            Assert.Null(unchanged.Statistics!.Verdict);
            return;
        }

        // Ожидающий повтор не должен считаться новым исполнением и не меняет чужую отмену.
        var again = Call(new { }, token);
        await delivery.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        var retry = await again;
        Assert.True(retry.GetProperty("retry").GetBoolean());
        Assert.Equal(id, retry.GetProperty("id").GetString());
        Assert.Equal(1, retry.GetProperty("attempt").GetInt32());
        var second = new { id, attempt = 1, key = "a" };
        var accepted = Call(second, token);
        var duplicate = Call(second, token);
        var competing = Call(new { id, attempt = 1, key = "b" }, token);
        var saved = await accepted;
        Assert.Equal(2, saved.GetProperty("attempt").GetInt32());
        Assert.Equal(saved.GetRawText(), (await duplicate).GetRawText());
        Assert.Equal("attempt", (await competing).GetProperty("message").GetString());
        Assert.Equal(3, reads);
        var exhausted = await Call(new { id, attempt = 2, key = "c" }, token);
        Assert.Equal("statistics", exhausted.GetProperty("message").GetString());
        var failed = (await Stores().Research.Read(run.Id, token))!;
        Assert.False(failed.Active);
        Assert.Equal(ResearchStatus.Error, failed.State);
        Assert.Equal("failed", failed.Statistics!.State);
        Assert.Equal(3, failed.Statistics.Attempt);
        Assert.Equal(new[] { "initial", "a", "c" }, failed.Statistics.Keys);
        Assert.Equal(4, reads);
    }
}
