using Simulator.Persistence.Database;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Simulator.WebApi.Controllers;
using Simulator.Hosting.Extensions;
using Serilog;
using Serilog.Events;
using Simulator.Contracts.Diagnostics;
using Simulator.Application.Studies;
using Simulator.Contracts.Studies;
using Simulator.WebApi.Background;
using Simulator.WebApi.Integrations;
using Xunit;
using Simulator.Application.Storage.CandleHistory;
using Simulator.Application.Storage.Repositories;

namespace Simulator.Postgres.Tests;

public sealed partial class CandleCacheTests : TestDatabase
{
    private const long Hour = 3600000;
    private const string Symbol = "ATOMUSDT";
    private static readonly JsonElement Call = JsonSerializer.SerializeToElement(new { id = 1 });

    private sealed class Clock : TimeProvider
    {
        internal long Now = 72 * Hour + 30000;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeMilliseconds(Now);
    }

    private sealed class Exchange : IBybitMinutes
    {
        internal readonly HashSet<(string Symbol, int Minutes, long At)> Downloaded = [];
        internal Clock? Clock;
        internal bool Failed;
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task? Pause;
        internal Exception? ListingFailure;
        public Task<long> Listing(string symbol, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return ListingFailure == null ? Task.FromResult(0L) : Task.FromException<long>(ListingFailure);
        }
        public Task<List<Minute>> Page(string symbol, long from, long to, CancellationToken token,
            Dictionary<long, string>? defects = null, int minutes = 1)
        {
            if (Failed && symbol == "BTCUSDT" && minutes == 60)
            {
                throw new HttpRequestException();
            }
            if (Clock != null)
            {
                Clock.Now = 73 * Hour + 30000;
            }
            var rows = new List<Minute>();
            var step = minutes * 60000L;
            for (var at = from; at < to; at += step)
            {
                Assert.True(Downloaded.Add((symbol, minutes, at)));
                rows.Add(new(symbol, at, at + step, at + step, 10, 20, 5, minutes == 1 ? 11 : 12, 3,
                    minutes == 1 ? ResearchContract.Source : MarketInput.HourSource));
            }
            Entered.TrySetResult();
            return Pause == null ? Task.FromResult(rows) : Wait(rows, token);
        }

        private async Task<List<Minute>> Wait(List<Minute> rows, CancellationToken token)
        {
            await Pause!.WaitAsync(token);
            return rows;
        }
    }

    private static CandleBudget Budget(long limit = 32000000)
    {
        var budget = new CandleBudget();
        budget.Update(2 * limit, 100);
        return budget;
    }

    [Fact]
    public async Task SharedFactorySurvivesCancellationAndPressure()
    {
        var token = TestContext.Current.CancellationToken;
        var budget = Budget(10000);
        using var cache = new CandleCache(budget, token);
        var key = new BlockKey(Symbol, 1, 0, 1);
        var ready = new TaskCompletionSource<CandleBlock?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var first = CancellationTokenSource.CreateLinkedTokenSource(token);
        var a = cache.Read(key, 5000, ct => new(ready.Task.WaitAsync(ct)), first.Token).AsTask();
        var b = cache.Read(key, 5000, _ => throw new InvalidOperationException(), token);
        first.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => a);
        ready.SetResult(new(key, [], [], 5000));
        Assert.NotNull(await b);
        Assert.Equal(1, cache.Waits);
        Assert.Equal(1, cache.Misses);
        foreach (var revision in new[] { 2, 1, 3 })
        {
            var current = key with { Revision = revision };
            await cache.Read(current, 5000, _ => ValueTask.FromResult<CandleBlock?>(new(current, [], [], 5000)), token);
        }
        Assert.Contains(key, cache.Keys);
        Assert.DoesNotContain(key with { Revision = 2 }, cache.Keys);
        budget.Update(0, 25);
        cache.CheckPressure();
        Assert.Empty(cache.Keys);
        Assert.Equal(0, cache.Weight);
    }

    [Fact]
    public async Task StartupCatchesTailAndRestartsWithoutDownloadingTwice()
    {
        var token = TestContext.Current.CancellationToken;
        var clock = new Clock();
        var source = new Exchange { Clock = clock };
        var store = new TestStores(Connection);
        using var journal = new ResearchJournal(new LoggerConfiguration());
        foreach (var limit in new[] { 32000000, 1500000, 0 })
        {
            using var cache = new CandleCache(Budget(limit), token);
            var history = new PostgresHistory(store.Contexts, cache);
            var loader = new HistoryLoader(history, source, null);
            await new CandleWarmup(source, loader, cache, journal, DefaultOptions(), clock).Warm(token);
            Assert.InRange(cache.Weight, 0, limit);
            var keys = cache.Keys;
            var before = cache.Misses;
            foreach (var symbol in new[] { "BTCUSDT", "ETHUSDT" })
            {
                foreach (var minutes in new[] { 1, 60 })
                {
                    if (limit > 0)
                    {
                        Assert.Contains(keys, x => x.Symbol == symbol && x.Minutes == minutes && x.End >= 73 * Hour);
                    }
                    Assert.Equal(73 * 60 / minutes, await history.Read(symbol, 0, 74 * Hour, long.MaxValue, token,
                        minutes: minutes).CountAsync(token));
                }
            }
            if (limit == 32000000)
            {
                Assert.Equal(before, cache.Misses);
            }
        }
        Assert.Equal(2 * 73 * 61, source.Downloaded.Count);
    }

    [Fact]
    public async Task FailedSeriesDoesNotStopOthers()
    {
        var token = TestContext.Current.CancellationToken;
        var source = new Exchange { Failed = true };
        using var cache = new CandleCache(Budget(), token);
        var history = new PostgresHistory(new ResearchDbFactory(Connection), cache);
        using var journal = new ResearchJournal(new LoggerConfiguration());
        var clock = new Clock { Now = 2 * Hour };
        await new CandleWarmup(source, new HistoryLoader(history, source, null), cache, journal, DefaultOptions(), clock).Warm(token);
        Assert.Equal(242, source.Downloaded.Count);
    }

    [Fact]
    public async Task CorrectionsRetainPinnedRows()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new TestStores(Connection);
        var writer = new PostgresHistory(store.Contexts);
        using var cache = new CandleCache(Budget(), token);
        var reader = new PostgresHistory(store.Contexts, cache);
        var bar = new Minute(Symbol, 0, 60000, 60000, 10, 20, 5, 11, 1, ResearchContract.Source);
        await writer.ImportAsync([JsonSerializer.Serialize(bar)], token);
        var old = await reader.Revision(token);
        Assert.Equal(bar, await reader.Read(Symbol, 0, Hour, old, token).SingleAsync(token));
        var changed = bar with { Close = 12, Available = 120000 };
        await writer.ImportAsync([JsonSerializer.Serialize(changed)], token);
        Assert.Equal(changed, await reader.Read(Symbol, 0, Hour, long.MaxValue, token).SingleAsync(token));
        Assert.Equal(bar, await reader.Read(Symbol, 0, Hour, old, token).SingleAsync(token));
        Assert.Equal(bar, await reader.Read(Symbol, 0, Hour, long.MaxValue, token, Hour, 120000).SingleAsync(token));
    }
    [Fact]
    public async Task FiveNewProfilePairs()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new TestStores(Connection);
        var exchange = new Exchange();
        using var log = new ResearchJournal(new LoggerConfiguration());
        using var cache = new CandleCache(Budget(), token);
        var start = DateTimeOffset.UnixEpoch.AddDays(65).AddMinutes(15);
        var form = new Conditions(Symbol, "LONG", start, start.AddDays(3), 50, 500, 5, 50, 10, 10, 20);
        var args = JsonSerializer.SerializeToElement(new { from = start, to = form.End, scale = "H1" });
        var round = 0;
        async Task<(string Result, long[] Rows)> Measure(bool enabled)
        {
            var history = new PostgresHistory(store.Contexts, enabled ? cache : null);
            var loader = new HistoryLoader(history, exchange, null);
            var download = loader.ForRun();
            var market = new MarketSource(exchange, store.Market, history, loader);
            var original = (await store.Research.Create($"key{++round}", Call, form, _ => Task.FromResult("v"),
                owner: $"profile{round}", token: token)).Run!;
            var run = original;
            using var trace = new CandleSqlTrace(Connection);
            var calls = exchange.Downloaded.Count;
            var timer = Stopwatch.StartNew();
            for (var step = 0; run.DataVersion == null && step < 80; step++)
            {
                run = await download.Step(run, token);
            }
            Assert.NotNull(run.DataVersion);
            var preparation = timer.Elapsed.TotalMilliseconds;
            var stats = history.Metrics;
            var scanned = stats.MinutesRead;
            for (var step = 0; run.Session == null && step < 60; step++)
            {
                run = await market.Load(run, token);
            }
            Assert.NotNull(run.Session);
            run = (await store.Research.Change(original, run with { ContextRead = true, Sequence = 1 }, token))!;
            Assert.Null(await store.Research.Calculation(run.Id, token));
            var reply = Assert.IsAssignableFrom<IValueHttpResult>(await new MarketMcp(new NewsSource(null), market, store.Research, store.News, log)
                .Invoke(run, Call, "market", JsonSerializer.SerializeToElement(new { }), token));
            var analysis = JsonSerializer.Serialize(reply.Value);
            Assert.Contains("result", analysis);
            var context = timer.Elapsed.TotalMilliseconds - preparation;
            var prior = stats.MinutesRead;
            var page = Assert.IsAssignableFrom<IValueHttpResult>(await new HistoryAccess(history, exchange, loader, store.Research)
                .Query(run, Call, args, token));
            var text = JsonSerializer.Serialize(page.Value);
            Assert.Contains("result", text);
            long[] rows = [scanned, prior - scanned + stats.JsonMinutes, stats.HoursRead + stats.JsonHours, stats.MinutesRead - prior];
            var total = timer.Elapsed.TotalMilliseconds;
            TestContext.Current.SendDiagnosticMessage($"AC2 {round} cached={enabled} rows={string.Join(',', rows)} json={stats.JsonMinutes}/{stats.JsonHours}/{stats.JsonBytes} ms={preparation:F1}/{context:F1}/{total - preparation - context:F1}/{total:F1} hits={cache.Hits} misses={cache.Misses} bytes={cache.Weight} sql={trace.Total} metadata={trace.Metadata} stamps={trace.Fingerprints}/{trace.FingerprintMs:F2}ms snapshotSql={trace.Snapshots} bybitBars={exchange.Downloaded.Count - calls} peak={Process.GetCurrentProcess().PeakWorkingSet64}");
            Assert.Equal(enabled ? 3 : 0, trace.Fingerprints);
            if (round > 2)
            {
                // Независимая сверка с календарём и фактическими снимками, вне замера.
                var snapshots = new List<Minute>();
                foreach (var symbol in run.Instruments())
                {
                    snapshots.AddRange(await store.Market.Earlier(run.Id, symbol, token));
                }
                var edges = snapshots.LongCount(x => x.Closed - x.Opened == 60000);
                var hours = snapshots.Count - edges;
                Assert.Equal(321, edges);
                Assert.Equal(4680, hours);
                Assert.Equal(enabled ? 0 : edges, stats.JsonMinutes);
                Assert.Equal(enabled ? 0 : hours, stats.JsonHours);
                const long selection = 3 * 24 * 60;
                long[] expected = [6 * selection + edges, 3 * selection + 3 * edges, 3 * hours, selection];
                Assert.Equal(enabled ? new long[4] : expected, rows);
                Assert.Equal(stats.MinutesRead + stats.HoursRead, trace.CandleRows);
            }
            var calculation = await store.Research.Calculation(run.Id, token) ?? throw new InvalidDataException();
            Assert.Contains(ResearchProtocol.Hash(calculation), analysis);
            var report = JsonSerializer.Deserialize<MarketAnalysis.Report>(calculation, ResearchProtocol.Json)!;
            Assert.Equal(run.Id, report.Run);
            return (run.DataVersion + JsonSerializer.Serialize(report with { Run = "normalized" }, ResearchProtocol.Json) + text, rows);
        }

        await Measure(true);
        await Measure(true);
        var downloaded = exchange.Downloaded.Count;
        for (var pair = 0; pair < 5; pair++)
        {
            var control = await Measure(false);
            var repeat = await Measure(true);
            Assert.Equal(control.Result, repeat.Result);
            Assert.Equal(downloaded, exchange.Downloaded.Count);
            for (var i = 0; i < control.Rows.Length; i++)
            {
                Assert.True(control.Rows[i] > 0 && repeat.Rows[i] * 10 <= control.Rows[i]);
            }
        }
    }
    [Fact]
    public async Task RestoresPinnedEdgeAfterCorrectionAndRollback()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new TestStores(Connection);
        using var cache = new CandleCache(Budget(), token);
        var history = new PostgresHistory(store.Contexts, cache);
        var start = DateTimeOffset.UnixEpoch.AddDays(65).AddMinutes(1);
        var form = new Conditions(Symbol, "LONG", start, start.AddDays(1), 50, 500, 5, 50, 10, 10, 20);
        var run = (await store.Research.Create("pin", Call, form, _ => Task.FromResult("v"), owner: "a", token: token)).Run!;
        var at = start.ToUnixTimeMilliseconds();
        var bar = new Minute(Symbol, at - 60000, at, at, 10, 20, 5, 11, 1, ResearchContract.Source);
        await history.ImportAsync([JsonSerializer.Serialize(bar)], token);
        await store.Market.PinHours(run.Id, Symbol, -1, [bar], token);
        Assert.Equal(bar, Assert.Single(await store.Market.Earlier(run, Symbol, history, token)));
        Assert.Equal(0, history.Metrics.JsonMinutes);
        var revision = await history.Revision(token);
        var writer = new PostgresHistory(store.Contexts);
        await Assert.ThrowsAsync<Microsoft.EntityFrameworkCore.DbUpdateException>(() =>
            writer.ImportAsync([JsonSerializer.Serialize(bar with { Close = 0 })], token));
        Assert.Equal(revision, await history.Revision(token));
        await writer.ImportAsync([JsonSerializer.Serialize(bar with { Close = 14 })], token);
        Assert.Equal(bar, Assert.Single(await store.Market.Earlier(run, Symbol, history, token)));
        Assert.Equal(1, history.Metrics.JsonMinutes);
        Assert.Equal(14, (await history.Read(Symbol, at - 60000, at, long.MaxValue, token).SingleAsync(token)).Close);
    }

    [Fact]
    public async Task PartialOverlapEvictionAndFallback()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new TestStores(Connection);
        var source = new Exchange();
        var direct = new PostgresHistory(store.Contexts);
        var rows = await source.Page(Symbol, 0, 72 * Hour, token);
        await direct.Import(rows.Select(row => JsonSerializer.Serialize(row)), token);
        var budget = Budget(1150000);
        using var cache = new CandleCache(budget, token);
        var history = new PostgresHistory(store.Contexts, cache);
        foreach (var start in new[] { 0, 24, 0 })
        {
            long before = history.Metrics.MinutesRead;
            var expected = rows.Skip(start * 60).Take(2880);
            var actual = await history.Read(Symbol, start * Hour, (start + 48) * Hour, long.MaxValue, token).ToListAsync(token);
            Assert.Equal(expected, actual);
            TestContext.Current.SendDiagnosticMessage($"partial {start} read={history.Metrics.MinutesRead - before} hit={cache.Hits} evicted={cache.Evictions} weight={cache.Weight}");
            Assert.InRange(cache.Weight, 0, budget.Limit);
        }
        Assert.True(cache.Hits > 0 && cache.Evictions > 0);
        budget.Update(100, 100);
        cache.CheckPressure();
        Assert.Empty(cache.Keys);
        Assert.Equal(rows, await history.Read(Symbol, 0, 72 * Hour, long.MaxValue, token).ToListAsync(token));
        using var failed = new CandleCache(Budget(), token);
        failed.Dispose();
        Assert.Equal(rows, await new PostgresHistory(store.Contexts, failed).Read(Symbol, 0, 72 * Hour, long.MaxValue, token).ToListAsync(token));
    }
    [Fact]
    public async Task HttpAndResearchDuringBackgroundDownload()
    {
        var token = TestContext.Current.CancellationToken;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new Exchange { Pause = gate.Task };
        using var cache = new CandleCache(Budget(), token);
        using var journal = new ResearchJournal(new LoggerConfiguration());
        var store = new TestStores(Connection);
        var history = new PostgresHistory(store.Contexts, cache);
        var loader = new HistoryLoader(history, source, null);
        var clock = new Clock { Now = Hour };
        var worker = new CandleWarmup(source, loader, cache, journal, DefaultOptions(), clock);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = Path.GetDirectoryName(Fixture.Settings) });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddHttpPresentation<ResearchController>();
        builder.Services.AddHostedService(_ => worker);
        await using var app = builder.Build();
        app.MapControllers();
        await app.StartAsync(token);
        try
        {
            await source.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
            using var client = new HttpClient();
            using var response = await client.GetAsync(app.Urls.Single() + "/health", token);
            response.EnsureSuccessStatusCode();
            var conditions = new Conditions("BTCUSDT", "LONG", DateTimeOffset.UnixEpoch,
                DateTimeOffset.UnixEpoch.AddHours(1), 50, 500, 5, 50, 10, 10, 20);
            var run = (await store.Research.Create("during", Call, conditions, _ => Task.FromResult("v"),
                owner: "during", token: token)).Run!;
            var download = loader.ForRun();
            run = await download.Step(run, token);
            var overlap = download.Step(run, token);
            gate.SetResult();
            run = await overlap;
            await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(30), token);
            Assert.Equal(60, run.Preparation!.Counts["BTCUSDT"]);
            Assert.Equal(122, source.Downloaded.Count);
        }
        finally
        {
            gate.TrySetResult();
            await app.StopAsync(token);
        }
    }
    [Theory]
    [InlineData("CacheFinished", LogEventLevel.Information)]
    [InlineData("CacheIncomplete", LogEventLevel.Warning)]
    [InlineData("CacheCancelled", LogEventLevel.Information)]
    [InlineData("CacheFailure", LogEventLevel.Error)]
    public async Task OneTimedOutcome(string expected, LogEventLevel level)
    {
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var source = new Exchange { ListingFailure = expected switch
        {
            "CacheIncomplete" => new HttpRequestException("private"),
            "CacheFailure" => new IOException("private"),
            _ => null,
        } };
        var events = new Events();
        using var journal = new ResearchJournal(new LoggerConfiguration().WriteTo.Sink(events));
        using var cache = new CandleCache(Budget(), token);
        var loader = new HistoryLoader(new PostgresHistory(new ResearchDbFactory(Connection), cache), source, null);
        var warm = new CandleWarmup(source, loader, cache, journal, DefaultOptions(), new Clock { Now = 0 });
        if (expected == "CacheCancelled")
        {
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => warm.Warm(cancellation.Token));
        }
        else
        {
            await warm.Warm(token);
        }

        var entry = Assert.Single(events.Items, e => ((ScalarValue)e.Properties["ElapsedMs"]).Value != null);
        Assert.Equal(expected, entry.RenderMessage());
        Assert.Equal(level, entry.Level);
        Assert.Equal(entry.TraceId, events.Items.First().TraceId);
        Assert.All(events.Items, e => Assert.DoesNotContain("private", e.RenderMessage()));
    }
}
