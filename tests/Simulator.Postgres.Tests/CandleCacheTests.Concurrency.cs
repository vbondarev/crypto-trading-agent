using Simulator.Persistence.Database;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Simulator.Contracts.Diagnostics;
using Simulator.Contracts.Studies;
using Simulator.WebApi.Background;
using Simulator.WebApi.Extensions;
using Simulator.WebApi.Integrations;
using Xunit;
using Simulator.Application.Storage.CandleHistory;
using Simulator.Application.Storage.Repositories;

namespace Simulator.Postgres.Tests;

public sealed partial class CandleCacheTests
{
    private sealed class Events : ILogEventSink
    {
        internal readonly List<LogEvent> Items = [];
        public void Emit(LogEvent logEvent) => Items.Add(logEvent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UserJoiningWarmupProtectsBlockFromEviction(bool background)
    {
        var token = TestContext.Current.CancellationToken;
        using var cache = new CandleCache(Budget(10000), token) { Warming = true };
        var first = new BlockKey(Symbol, 1, 0, 1);
        var second = first with { Start = first.End };
        var third = first with { Start = second.End };
        var ready = new TaskCompletionSource<CandleBlock?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var warmup = cache.Read(first, 5000, ct => new(ready.Task.WaitAsync(ct)), token);
        cache.Warming = false;
        var user = cache.Read(first, 5000, _ => throw new InvalidOperationException(), token);
        cache.Warming = true;
        var follower = cache.Read(first, 5000, _ => throw new InvalidOperationException(), token);
        ready.SetResult(new(first, [], [], 5000));
        var block = await warmup;
        Assert.NotNull(block);
        Assert.Same(block, await user);
        Assert.Same(block, await follower);
        Assert.Equal(1, cache.Misses);
        Assert.Equal(2, cache.Waits);

        await cache.Read(second, 5000, _ => ValueTask.FromResult<CandleBlock?>(new(second, [], [], 5000)), token);
        cache.Warming = background;
        await cache.Read(third, 5000, _ => ValueTask.FromResult<CandleBlock?>(new(third, [], [], 5000)), token);
        Assert.Contains(first, cache.Keys);
        Assert.DoesNotContain(second, cache.Keys);
        Assert.Contains(third, cache.Keys);
        Assert.Equal(1, cache.Evictions);
    }

    [Fact]
    public async Task ReservationAndLateCompletion()
    {
        var token = TestContext.Current.CancellationToken;
        using var cache = new CandleCache(Budget(10000), token);
        var key = new BlockKey(Symbol, 1, 0, 1);
        var other = key with { Symbol = "ETHUSDT" };
        await cache.Read(other, 9000, _ => new ValueTask<CandleBlock?>(new CandleBlock(other, [], [], 9000)), token);
        var ready = new TaskCompletionSource<CandleBlock?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var old = cache.Read(key, 5000, _ => new(ready.Task), token);
        Assert.Empty(cache.Keys);
        Assert.Equal(5000, cache.Weight);
        cache.Invalidate(Symbol, 1, 0);
        var current = key with { Revision = 2 };
        await cache.Read(current, 5000, _ => new ValueTask<CandleBlock?>(new CandleBlock(current, [], [], 5000)), token);
        Assert.Equal(10000, cache.Weight);
        ready.SetResult(new(key, [], [], 5000));
        Assert.Equal(key, (await old)!.Key);
        Assert.Equal(current, Assert.Single(cache.Keys));
        Assert.Null(await cache.Read(other, 11000, _ => throw new InvalidOperationException(), token));
    }

    [Fact]
    public async Task PartialFailureReportsOnlyMissingHour()
    {
        var token = TestContext.Current.CancellationToken;
        var market = new Exchange { Failed = true };
        using var cache = new CandleCache(Budget(), token);
        var events = new Events();
        using var log = new ResearchJournal(new LoggerConfiguration().WriteTo.Sink(events));
        var history = new PostgresHistory(new ResearchDbFactory(Connection), cache);
        var seed = new HistoryLoader(history, new Exchange(), null);
        await seed.CreatePages().Read("BTCUSDT", 60, 0, Hour, Hour, token);
        await seed.CreatePages().Read("BTCUSDT", 60, 2 * Hour, 3 * Hour, 3 * Hour, token);
        var loader = new HistoryLoader(history, market, null);
        await new CandleWarmup(market, loader, cache, log, DefaultOptions(), new Clock { Now = 3 * Hour }).Warm(token);
        var gap = Assert.Single(events.Items, x => x.RenderMessage().StartsWith("CacheGap", StringComparison.Ordinal));
        Assert.Contains("ExpectedBars=1", gap.RenderMessage());
        Assert.Contains($"ClosedThroughUtcMs={2 * Hour}", gap.RenderMessage());
        Assert.Contains(events.Items, x => x.TraceId == gap.TraceId && x.RenderMessage().Contains("ExpectedBars=3 CoveredBars=2"));
        Assert.Contains(events.Items, x => x.RenderMessage().Contains("ETH Minutes=60 ExpectedBars=3 CoveredBars=3"));
    }

    [Fact]
    public async Task TwoProfilesCancelOneMcpCall()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new TestStores(Connection);
        var source = new Exchange();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Pause = gate.Task;
        using var cache = new CandleCache(Budget(), token);
        using var journal = new ResearchJournal(new LoggerConfiguration());
        var history = new PostgresHistory(store.Contexts, cache);
        var loader = new HistoryLoader(history, source, null);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = Path.GetDirectoryName(Fixture.Settings) });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton<IResearchStore>(store.Research);
        builder.Services.AddSingleton<IResearchJournal>(store.Research);
        builder.Services.AddSingleton<IResearchNews>(store.News);
        builder.Services.AddSingleton(journal);
        builder.Services.AddSingleton(new HistoryAccess(history, source, loader, store.Research));
        builder.Services.AddSingleton(new MarketMcp(new NewsSource(null), new MarketSource(source, store.Market, history, loader), store.Research, store.News, journal));
        await using var app = builder.Build();
        app.MapResearchMcp();
        await app.StartAsync(token);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var form = new Conditions(Symbol, "LONG", DateTimeOffset.UnixEpoch.AddHours(2),
            DateTimeOffset.UnixEpoch.AddHours(3), 50, 500, 5, 50, 10, 10, 20);
        async Task<string> Create(string profile)
        {
            var run = (await store.Research.Create(profile, Call, form, _ => Task.FromResult("v"),
                owner: profile, profile: Guid.NewGuid(), token: token)).Run!;
            var saved = await store.Research.Change(run, run with { DataVersion = "0-test", Session = profile, Sequence = 1, ContextRead = true }, token);
            return $"/mcp/{saved!.Id}/{saved.Generation}/{profile}";
        }

        var call = new { id = 1, method = "tools/call", @params = new { name = "history",
            arguments = new { from = "1970-01-01T00:00:00+00:00", to = "1970-01-01T02:00:00+00:00", scale = "M1" } } };
        try
        {
            var first = await Create("alice");
            var second = await Create("bob");
            using var wrong = await client.PostAsJsonAsync(first.Replace("/alice", "/bob"), call, token);
            Assert.Equal(HttpStatusCode.NotFound, wrong.StatusCode);
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            var cancelled = client.PostAsJsonAsync(first, call, cancellation.Token);
            await source.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
            var before = cache.Hits;
            var surviving = client.PostAsJsonAsync(second, call, token);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(15));
            while (Interlocked.Read(ref cache.Hits) == before)
            {
                await Task.Delay(10, deadline.Token);
            }
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
            gate.SetResult();
            using var response = await surviving;
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadAsStringAsync(token);
            Assert.Contains("result", result);
            Assert.DoesNotContain("alice", result);
            Assert.Equal(120, source.Downloaded.Count);
        }
        finally
        {
            gate.TrySetResult();
            await app.StopAsync(token);
        }
    }
    [Fact]
    public async Task MemoryPressureInContainer()
    {
        var token = TestContext.Current.CancellationToken;
        var budget = new CandleBudget();
        var available = await CandleBudget.Available(inContainer: true, token);
        budget.Update(available, 25);
        var initial = budget.Limit;
        TestContext.Current.SendDiagnosticMessage($"available={available} budget={initial}");
        Assert.Equal(Math.Max(0, available / 2 * 25 / 100), initial);
        using var cache = new CandleCache(budget, token);
        if (initial == 0)
        {
            Assert.False(cache.Enabled);
            return;
        }

        // В отдельном прогоне с малым GCHeapHardLimit довести доступный остаток ниже резерва.
        if (available is > 16000000 and <= 268435456 && Environment.GetEnvironmentVariable("DOTNET_GCHeapHardLimit") == "10000000")
        {
            var key = new BlockKey(Symbol, 1, 0, 1);
            await cache.Read(key, initial, _ => new ValueTask<CandleBlock?>(new CandleBlock(key, [], [], initial)), token);
            var pressure = new byte[available * 3 / 5];
            Array.Fill(pressure, (byte)1);
            var remaining = await CandleBudget.Available(inContainer: true, token);
            budget.Update(remaining, 25);
            cache.CheckPressure();
            TestContext.Current.SendDiagnosticMessage($"remaining={remaining} limit={budget.Limit} weight={cache.Weight} peak={System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64}");
            Assert.True(budget.Limit < initial);
            Assert.Empty(cache.Keys);
            GC.KeepAlive(pressure);
        }
        budget.Update(0, 25);
        Assert.False(cache.Enabled);
    }
}
