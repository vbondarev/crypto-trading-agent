using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Microsoft.AspNetCore.Http;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Simulator.Contracts.Diagnostics;
using Simulator.Contracts.Studies;
using Simulator.WebApi.Integrations;
using Xunit;
using Simulator.Application.Storage.CandleHistory;
using Simulator.Persistence.Database;
using Simulator.Persistence.Entities;
using Simulator.Application.Storage.Repositories;

namespace Simulator.Postgres.Tests;

public sealed class SharedPageTests : TestDatabase
{
    private const long Hour = MarketInput.Hour;
    private const string Symbol = "ATOMUSDT";

    private static List<Minute> Bars(string symbol, int minutes, long from, long to)
    {
        var result = new List<Minute>();
        var step = minutes * 60000L;
        for (var at = from; at < to; at += step)
        {
            result.Add(new(symbol, at, at + step, at + step, 1, 2, 1, 1, 3,
                minutes == 1 ? ResearchContract.Source : MarketInput.HourSource));
        }
        return result;
    }

    private sealed class Source : IBybitMinutes
    {
        internal readonly ConcurrentQueue<(string Symbol, int Minutes, long From, long To)> Calls = new();
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Empty { get; init; }

        public Task<long> Listing(string symbol, CancellationToken token) => Task.FromResult(0L);

        public async Task<List<Minute>> Page(string symbol, long from, long to, CancellationToken token,
            Dictionary<long, string>? defects = null, int minutes = 1)
        {
            Calls.Enqueue((symbol, minutes, from, to));
            if (Empty)
            {
                return [];
            }
            Entered.TrySetResult();
            await Release.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
            return Bars(symbol, minutes, from, to);
        }
    }

    private static Conditions Form(int start, int end) => new(Symbol, "LONG",
        DateTimeOffset.UnixEpoch.AddHours(start), DateTimeOffset.UnixEpoch.AddHours(end), 50, 500, 5, 50, 10, 10, 20);

    private sealed class Capture : ILogEventSink
    {
        internal readonly ConcurrentQueue<LogEvent> Events = new();
        internal readonly TaskCompletionSource Waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Emit(LogEvent entry)
        {
            Events.Enqueue(entry);
            if (entry.RenderMessage().StartsWith("PageWaiting", StringComparison.Ordinal))
            {
                Waiting.TrySetResult();
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PageJournalSeparatesProgressFromDiagnostics(bool debug)
    {
        var token = TestContext.Current.CancellationToken;
        var capture = new Capture();
        using var log = new ResearchJournal(new LoggerConfiguration()
            .MinimumLevel.Is(debug ? LogEventLevel.Debug : LogEventLevel.Information).WriteTo.Sink(capture));
        var history = new PostgresHistory(new ResearchDbFactory(Connection));
        var run = new Simulator.Contracts.Studies.Research(Guid.NewGuid().ToString("N"), Form(0, 1), "v", 1);
        var source = new Source();
        var loader = new HistoryLoader(history, source, null, log);
        await loader.ForRun().Step(run, token);
        var first = loader.CreatePages().Read(Symbol, 1, 0, Hour, Hour, token, run: run);
        await source.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
        var second = loader.CreatePages().Read(Symbol, 1, 0, Hour, Hour, token, run: run);
        try
        {
            if (debug)
            {
                await capture.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            }
        }
        finally
        {
            source.Release.TrySetResult();
        }
        await Task.WhenAll(first, second);
        var empty = new HistoryLoader(history, new Source { Empty = true }, null, log);
        await empty.CreatePages().Read(Symbol, 60, 0, Hour, Hour, token, run: run);
        var failed = new SharedPage(history, (_, _, _, _, _, _) => throw new IOException("sensitive"), log: log);
        await Assert.ThrowsAsync<IOException>(() => failed.Read(Symbol, 60, 0, Hour, Hour, token, run: run));
        var entries = capture.Events.ToArray();
        Assert.Contains(entries, e => e.Level == LogEventLevel.Information && e.RenderMessage().StartsWith("CoverageChecked"));
        Assert.Contains(entries, e => e.Level == LogEventLevel.Warning && e.RenderMessage().StartsWith("PageIncomplete"));
        Assert.Contains(entries, e => e.Level == LogEventLevel.Error && e.RenderMessage().StartsWith("PageFailed"));
        Assert.Equal(debug ? 1 : 0, entries.Count(e => e.RenderMessage().StartsWith("PageWaiting")));
        Assert.Equal(debug ? 1 : 0, entries.Count(e => e.RenderMessage().StartsWith("PageCommitted") && e.RenderMessage().Contains("CoveredBars=60")));
        Assert.All(entries, entry =>
        {
            Assert.Equal(run.Id, ((ScalarValue)entry.Properties["ResearchId"]).Value);
            Assert.Null(entry.Exception);
            var text = entry.RenderMessage() + string.Join(",", entry.Properties.Values);
            Assert.DoesNotContain(Symbol, text);
            Assert.DoesNotContain("sensitive", text);
        });
    }

    [Fact]
    public async Task WebPreparationAndSupplementShareMinutes()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new TestStores(Connection);
        var history = new PostgresHistory(store.Contexts);
        var source = new Source();
        var loader = new HistoryLoader(history, source, postgresSpacePath: null);
        var download = loader.ForRun();
        var body = System.Text.Json.JsonSerializer.SerializeToElement(new { });
        var one = (await store.Research.Create("one", body, Form(10, 12), _ => Task.FromResult("v"), owner: "a", token: token)).Run!;
        var two = (await store.Research.Create("two", body, Form(12, 13), _ => Task.FromResult("v"), owner: "b", token: token)).Run!;
        two = (await store.Research.Change(two, two with { DataVersion = "0-test", Sequence = 1,
            Session = "session", ContextRead = true }, token))!;
        one = await download.Step(one, token);
        var first = download.Step(one, token);
        await source.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
        var args = System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            from = "1970-01-01T10:00:00+00:00", to = "1970-01-01T12:00:00+00:00", scale = "M1",
        });
        var access = new HistoryAccess(history, source, loader, store.Research);
        var second = access.Query(two, body, args, token);
        source.Release.SetResult();
        var response = Assert.IsAssignableFrom<IValueHttpResult>(await second);
        Assert.Contains("result", System.Text.Json.JsonSerializer.Serialize(response.Value));
        one = await first;
        Assert.Equal(120, one.Preparation!.Counts[Symbol]);
        Assert.Single(source.Calls);
        var next = loader.ForRun();
        var covered = await next.Step(new Research("other", Form(10, 12), "v", 1), token);
        Assert.Equal(120, covered.Preparation!.Counts[Symbol]);
        Assert.Single(source.Calls);
    }

    [Fact]
    public async Task ProgressAcrossSeparatedGaps()
    {
        var token = TestContext.Current.CancellationToken;
        var history = new PostgresHistory(new ResearchDbFactory(Connection));
        var separator = Bars(Symbol, 1, 12 * Hour - 60000, 12 * Hour).Single();
        await history.Import([System.Text.Json.JsonSerializer.Serialize(separator)], token);
        var source = new Source();
        var loader = new HistoryLoader(history, source, postgresSpacePath: null);
        var a = loader.ForRun();
        var b = loader.ForRun();
        var left = await a.Step(new Research("a", Form(10, 12), "v", 1), token);
        var right = await b.Step(new Research("b", Form(11, 13), "v", 1), token);
        var first = a.Step(left, token);
        await source.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
        var second = b.Step(right, token);
        try
        {
            for (var i = 0; i < 100 && source.Calls.Count < 2; i++)
            {
                await Task.Delay(50, token);
            }
            Assert.Contains((Symbol, 1, 12 * Hour, 13 * Hour), source.Calls);
        }
        finally
        {
            source.Release.SetResult();
        }
        Assert.Equal(120, (await first).Preparation!.Counts[Symbol]);
        var partial = await second;
        Assert.Equal(60, partial.Preparation!.Counts[Symbol]);
        Assert.Equal(120, (await b.Step(partial, token)).Preparation!.Counts[Symbol]);
        Assert.Equal(2, source.Calls.Count);
    }

    [Fact]
    public async Task CorrectionsRespectCutoffAndPinnedInputs()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new TestStores(Connection);
        var history = new PostgresHistory(store.Contexts);
        var source = new Source();
        source.Release.SetResult();
        var loader = new HistoryLoader(history, source, postgresSpacePath: null);
        var market = new MarketSource(source, store.Market, history, loader);
        async Task<Research> Load(string owner)
        {
            var run = (await store.Research.Create(owner, System.Text.Json.JsonSerializer.SerializeToElement(1),
                Form(1, 2), _ => Task.FromResult("v"), owner: owner, token: token)).Run!;
            return await market.Load(await market.Load(run, token), token);
        }
        var old = await Load("old");
        var minute = Bars(Symbol, 1, 0, 60000).Single();
        await history.Import([System.Text.Json.JsonSerializer.Serialize(minute)], token);
        var revision = await history.Revision(token);
        await using var db = new ResearchDb(OwnerConnection);
        var original = await db.Set<CandleRow>().AsNoTracking().SingleAsync(x => x.Minutes == 60, token);
        foreach (var volume in new[] { 5, 9 })
        {
            var available = volume == 5 ? Hour : 3 * Hour;
            var correction = await db.Set<CandleRow>().AsNoTracking().SingleAsync(x => x.RevisionId == original.RevisionId, token);
            correction.RevisionId = 0;
            correction.Volume = volume;
            correction.AvailableAt = available;
            db.Add(correction);
            await db.SaveChangesAsync(token);
            await history.Import([System.Text.Json.JsonSerializer.Serialize(minute with
                { Volume = volume, Available = volume == 5 ? minute.Available : available })], token);
        }
        var fresh = await Load("new");
        var restarted = new TestStores(Connection);
        Assert.Equal(3, Assert.Single(await restarted.Market.Earlier(old.Id, Symbol, token)).Volume);
        Assert.Equal(5, Assert.Single(await restarted.Market.Earlier(fresh.Id, Symbol, token)).Volume);
        Assert.Equal(3, (await history.Read(Symbol, 0, Hour, revision, token, 2 * Hour).SingleAsync(token)).Volume);
        Assert.Equal(5, (await history.Read(Symbol, 0, Hour, long.MaxValue, token, 2 * Hour).SingleAsync(token)).Volume);
        Assert.Single(source.Calls);
    }

    [Fact]
    public async Task RequiredGapStopsAfterRetryAndEarlyGapIsMarked()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new TestStores(Connection);
        var history = new PostgresHistory(store.Contexts);
        var source = new Source { Empty = true };
        var loader = new HistoryLoader(history, source, postgresSpacePath: null);
        var download = loader.ForRun();
        var run = (await store.Research.Create("gap", System.Text.Json.JsonSerializer.SerializeToElement(1),
            Form(1, 2), _ => Task.FromResult("v"), owner: "test", token: token)).Run!;
        var current = run;
        for (var i = 0; i < 10 && current.Active; i++)
        {
            current = await download.Step(current, token);
        }
        Assert.Equal(ResearchStatus.MissingData, current.State);
        Assert.Equal(2, source.Calls.Count(x => x.Symbol == Symbol));
        var market = new MarketSource(source, store.Market, history, loader);
        var early = await market.Load(await market.Load(run, token), token);
        Assert.Contains(Symbol, early.MarketCursor!.Gaps);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(60)]
    public async Task ConcurrentTailAndIndependentSeries(int minutes)
    {
        var token = TestContext.Current.CancellationToken;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tail = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var log = new ConcurrentQueue<(string Symbol, int Minutes, long From, long To)>();
        SharedPage Create() => new(new PostgresHistory(new ResearchDbFactory(Connection)), async (s, a, b, ct, _, m) =>
        {
            log.Enqueue((s, m, a, b));
            if (s == Symbol && m == minutes && a == 10 * Hour)
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
            }
            if (a == 12 * Hour)
            {
                tail.TrySetResult();
            }
            return Bars(s, m, a, b);
        });
        var first = Create().Read(Symbol, minutes, 10 * Hour, 12 * Hour, 12 * Hour, token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
        var second = Create().Read(Symbol, minutes, 11 * Hour, 13 * Hour, 13 * Hour, token);
        try
        {
            await tail.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.False(second.IsCompleted);
            Assert.NotEmpty(await Create().Read("ETHUSDT", minutes, 10 * Hour, 11 * Hour, 11 * Hour, token));
            Assert.NotEmpty(await Create().Read(Symbol, 61 - minutes, 10 * Hour, 11 * Hour, 11 * Hour, token));
        }
        finally
        {
            release.TrySetResult();
        }
        Assert.Equal(Bars(Symbol, minutes, 10 * Hour, 12 * Hour), await first);
        Assert.Equal(Bars(Symbol, minutes, 11 * Hour, 13 * Hour), await second);
        Assert.Equal(Bars(Symbol, minutes, 10 * Hour, 13 * Hour),
            await Create().Read(Symbol, minutes, 10 * Hour, 13 * Hour, 13 * Hour, token));
        Assert.Equal(4, log.Count);
        Assert.Contains((Symbol, minutes, 12 * Hour, 13 * Hour), log);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task CancelObservers(bool owner, bool waiter)
    {
        var token = TestContext.Current.CancellationToken;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var page = new SharedPage(new PostgresHistory(new ResearchDbFactory(Connection)), async (s, a, b, ct, _, m) =>
        {
            Interlocked.Increment(ref calls);
            entered.TrySetResult();
            await gate.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            return Bars(s, m, a, b);
        });
        using var one = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var two = CancellationTokenSource.CreateLinkedTokenSource(token);
        var first = page.Read(Symbol, 60, 0, Hour, Hour, one.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
        var second = page.Read(Symbol, 60, 0, Hour, Hour, two.Token);
        if (owner)
        {
            await one.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        }
        if (waiter)
        {
            await two.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        }
        gate.SetResult();
        if (!owner)
        {
            Assert.Single(await first);
        }
        if (!waiter)
        {
            Assert.Single(await second);
        }
        await using var db = new ResearchDb(Connection);
        for (var i = 0; i < 100 && await db.Set<CandleLease>().AnyAsync(token); i++)
        {
            await Task.Delay(50, token);
        }
        Assert.Empty(await db.Set<CandleLease>().ToListAsync(token));
        Assert.Single(await db.Set<CandleRow>().ToListAsync(token));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeferredFailureChecksActualCoverage(bool filled)
    {
        var token = TestContext.Current.CancellationToken;
        var history = new PostgresHistory(new ResearchDbFactory(Connection));
        var held = (await history.Reserve(Symbol, 60, 0, Hour, [], token)).Lease!;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var page = new SharedPage(history, (_, _, _, _, _, _) =>
        {
            entered.TrySetResult();
            throw new HttpRequestException();
        });
        var first = page.Read(Symbol, 60, 0, Hour, 2 * Hour, token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
        Assert.NotNull(await history.Publish(Symbol, held, Bars(Symbol, 60, 0, Hour), token));
        Assert.Single(await first);
        if (filled)
        {
            var other = (await history.Reserve(Symbol, 60, Hour, 2 * Hour, [], token)).Lease!;
            Assert.NotNull(await history.Publish(Symbol, other, Bars(Symbol, 60, Hour, 2 * Hour), token));
            Assert.Single(await page.Read(Symbol, 60, Hour, 2 * Hour, 2 * Hour, token));
        }
        else
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => page.Read(Symbol, 60, Hour, 2 * Hour, 2 * Hour, token));
        }
    }

    [Fact]
    public async Task PublishReturnsActualCoverageAndKeepsSourceFailure()
    {
        var token = TestContext.Current.CancellationToken;
        var history = new PostgresHistory(new ResearchDbFactory(Connection));
        var lease = (await history.Reserve(Symbol, 1, 0, 120000, [], token)).Lease!;
        var minute = Bars(Symbol, 1, 0, 60000).Single();
        await history.Import([System.Text.Json.JsonSerializer.Serialize(minute)], token);
        var actual = await history.Publish(Symbol, lease,
            [minute with { Opened = 60000, Closed = 120000, Available = long.MaxValue }], token);
        Assert.Equal(0L, Assert.Single(actual!));

        await using var db = new ResearchDb(OwnerConnection);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION fail_cleanup() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'cleanup'; END; $$;
            CREATE TRIGGER blocked BEFORE DELETE ON candle_leases FOR EACH ROW EXECUTE FUNCTION fail_cleanup();
            """, token);
        var source = new HttpRequestException("synthetic");
        var page = new SharedPage(history, (_, _, _, _, _, _) => throw source);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => page.Read(Symbol, 1, 60000, 120000, 120000, token));
        Assert.Same(source, error);
        Assert.Equal(nameof(PostgresException), error.Data["LeaseCleanup"]);
        await db.Database.ExecuteSqlRawAsync("""
            DROP FUNCTION fail_cleanup() CASCADE;
            UPDATE candle_leases SET expires_at=now()-interval '1 second'
            """, token);
        var next = (await history.Reserve(Symbol, 1, 60000, 120000, [], token)).Lease;
        Assert.NotNull(next);
    }

    [Fact]
    public async Task PartialFailureAndExpiredResponse()
    {
        var token = TestContext.Current.CancellationToken;
        var history = new PostgresHistory(new ResearchDbFactory(Connection));
        var ranges = new List<(long, long)>();
        var page = new SharedPage(history, (s, a, b, _, _, m) =>
        {
            ranges.Add((a, b));
            var rows = Bars(s, m, a, b);
            if (ranges.Count == 1)
            {
                rows[1] = rows[1] with { Volume = null };
                rows.RemoveAt(3);
            }
            if (ranges.Count == 2)
            {
                throw new TaskCanceledException();
            }
            return Task.FromResult(rows);
        });
        Assert.Equal(2, (await page.Read(Symbol, 60, 0, 4 * Hour, 4 * Hour, token)).Count);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => page.Read(Symbol, 60, 0, 4 * Hour, 4 * Hour, token));
        var old = (await history.Reserve(Symbol, 60, Hour, 2 * Hour, [], token)).Lease!;
        await using var db = new ResearchDb(OwnerConnection);
        await db.Database.ExecuteSqlRawAsync("UPDATE candle_leases SET expires_at=now()-interval '1 second'", token);
        var restarted = new PostgresHistory(new ResearchDbFactory(Connection));
        Assert.Equal(4, (await page.Read(Symbol, 60, 0, 4 * Hour, 4 * Hour, token)).Count);
        Assert.Null(await restarted.Publish(Symbol, old, Bars(Symbol, 60, Hour, 2 * Hour), token));
        Assert.Equal([(0L, 4 * Hour), (Hour, 2 * Hour), (Hour, 2 * Hour), (3 * Hour, 4 * Hour)], ranges);
        Assert.Equal(4, await db.Set<CandleRow>().CountAsync(token));
    }

    [Fact]
    public async Task IndependentProcessesUseOneJournal()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE requests (minutes int, first_at bigint, end_at bigint);
            GRANT SELECT, INSERT ON requests TO research_app
            """, token);
        var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true };
        info.ArgumentList.Add(typeof(Program).Assembly.Location);
        info.ArgumentList.Add("--shared-page");
        info.Environment["PAGE_TEST_DB"] = Connection;
        using var first = Process.Start(info)!;
        using var second = Process.Start(info)!;
        await Task.WhenAll(first.WaitForExitAsync(token), second.WaitForExitAsync(token)).WaitAsync(TimeSpan.FromSeconds(90), token);
        Assert.Equal(0, first.ExitCode);
        Assert.Equal(0, second.ExitCode);
        foreach (var minutes in new[] { 1, 60 })
        {
            var step = minutes * 60000L;
            var starts = await db.Database.SqlQuery<long>($"""
                SELECT generate_series(first_at,end_at-{step},{step}) AS "Value" FROM requests WHERE minutes={minutes}
                """).ToListAsync(token);
            Assert.Equal(Enumerable.Range(0, 1001).Select(i => i * step), starts.Order());
        }
    }

    internal static async Task<int> Child()
    {
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("PAGE_TEST_DB"));
        if (settings.Host is not ("127.0.0.1" or "db") || settings.Database?.StartsWith("test_", StringComparison.Ordinal) != true ||
            !Guid.TryParseExact(settings.Database[5..], "N", out _))
        {
            return 2;
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var db = new ResearchDb(settings.ConnectionString);
        var page = new SharedPage(new PostgresHistory(new ResearchDbFactory(settings.ConnectionString)), async (s, a, b, ct, _, m) =>
        {
            await db.Database.ExecuteSqlAsync($"INSERT INTO requests VALUES ({m},{a},{b})", ct);
            await Task.Delay(250, ct);
            return Bars(s, m, a, b);
        });
        foreach (var minutes in new[] { 1, 60 })
        {
            await db.Database.ExecuteSqlAsync($"INSERT INTO requests VALUES ({-minutes},0,0)", token);
            while (await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM requests WHERE minutes={-minutes}").CountAsync(token) < 2)
            {
                await Task.Delay(50, token);
            }
            var step = minutes * 60000L;
            var bars = await page.Read(Symbol, minutes, 0, 1000 * step, 1001 * step, token);
            bars.AddRange(await page.Read(Symbol, minutes, 1000 * step, 1001 * step, 1001 * step, token));
            if (!bars.SequenceEqual(Bars(Symbol, minutes, 0, 1001 * step)))
            {
                return 1;
            }
        }
        return 0;
    }
}
