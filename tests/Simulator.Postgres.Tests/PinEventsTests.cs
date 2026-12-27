using System.Security.Cryptography;
using System.Text;
using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Simulator.Application.Storage.News;
using Simulator.Contracts.Studies;
using Simulator.Persistence.Database;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed class PinEventsTests : TestDatabase
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Id(string body) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)));

    private async Task<Research> CreateAsync(string owner, CancellationToken token)
    {
        var store = Stores();
        var start = DateTimeOffset.UnixEpoch.AddDays(1);
        var form = new Conditions("ATOMUSDT", "LONG", start, start.AddDays(1), 50, 500, 5, 50, 10, 10, 20);
        var run = (await store.Research.Create(owner, JsonSerializer.SerializeToElement(1), form, _ => Task.FromResult("v"),
            owner: owner, profile: Guid.NewGuid(), token: token)).Run!;
        return (await store.Research.Change(run, run with
        {
            ContextRead = true, Sequence = 2, Session = owner, MarketDigest = "market", DataVersion = "1-pin",
        }, token))!;
    }

    private static Task<PinnedNews?> PinAsync(ResearchDb db, Research run, string[] events, CancellationToken token,
        NewsSelection? selection = null) =>
        new ResearchNewsStore(db).PinNews(run, "Fed", ["proof"], events, [], "report", token, selection);

    private static void CheckSnapshot(PinnedNews? result, params string[] events)
    {
        Assert.NotNull(result);
        Assert.Equal("Fed", result.Sources);
        Assert.Equal("report", result.Report);
        Assert.Equal(Id("report"), result.Digest);
        var versions = JsonSerializer.Serialize(events.Select(Id));
        Assert.Equal("{\"evidence\":[\"proof\"],\"directory\":[],\"selection\":null,\"series\":null,\"versions\":" + versions + "}", result.Evidence);
    }

    private async Task CheckRowsAsync(int snapshots, params string[] bodies)
    {
        await using var verify = new ResearchDb(OwnerConnection);
        Assert.Equal(snapshots, await verify.ResearchNews.CountAsync(Token));
        var rows = await verify.EventVersions.ToDictionaryAsync(x => x.Id, x => x.Body, Token);
        Assert.Equal(bodies.Length, rows.Count);
        foreach (var body in bodies)
        {
            Assert.Equal(body, rows[Id(body)]);
        }
    }

    [Fact]
    public async Task EvidenceRetainsEveryOccurrenceAcrossMixedAndExistingVersions()
    {
        await using var db = new ResearchDb(Connection);
        const string a = "новость 'A'";
        const string b = "B\n{}";
        CheckSnapshot(await PinAsync(db, await CreateAsync("empty", Token), [], Token));
        CheckSnapshot(await PinAsync(db, await CreateAsync("one", Token), [a], Token), a);
        var run = await CreateAsync("mixed", Token);
        CheckSnapshot(await PinAsync(db, run, [a, b, a, b], Token), a, b, a, b);
        CheckSnapshot(await PinAsync(db, run, ["replacement"], Token), a, b, a, b);
        CheckSnapshot(await PinAsync(db, await CreateAsync("existing", Token), [a, b, a], Token), a, b, a);
        await CheckRowsAsync(4, a, b);
    }

    [Fact]
    public async Task InvalidRunAndStaleSelectionCannotWriteEvents()
    {
        var run = await CreateAsync("stale", Token);
        await using var db = new ResearchDb(Connection);
        var selection = await new ResearchNewsStore(db).SelectNewsAsync("ETHUSDT", Token);
        var channel = selection.Channels.First();
        Assert.Null(await PinAsync(db, run with { Generation = run.Generation + 1 }, ["A"], Token));
        Assert.Null(await PinAsync(db, run with { Session = "other" }, ["B"], Token));
        Assert.Null(await PinAsync(db, run, ["C"], Token, selection with { Generation = selection.Generation + 1 }));
        Assert.Null(await PinAsync(db, run, ["D"], Token, selection with { Channels = [channel with { Epoch = channel.Epoch + 1 }] }));
        await CheckRowsAsync(0);
    }

    private sealed class Probe(Action? afterInsert = null) : DbCommandInterceptor
    {
        internal TaskCompletionSource Attempt { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("pg_try_advisory_xact_lock", StringComparison.Ordinal))
            {
                Attempt.TrySetResult();
            }
            return new(result);
        }

        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            int result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("event_versions", StringComparison.Ordinal))
            {
                afterInsert?.Invoke();
            }
            return new(result);
        }
    }

    private ResearchDb Observe(Probe probe) =>
        new(new DbContextOptionsBuilder<ResearchDb>().UseNpgsql(Connection).AddInterceptors(probe).Options);

    [Fact]
    public async Task CancellationWhileWaitingForJournalLeavesNoRows()
    {
        var run = await CreateAsync("waiting", Token);
        await using var holder = new ResearchDb(OwnerConnection);
        await using var tx = await holder.Database.BeginTransactionAsync(Token);
        await holder.LockJournal(ResearchDb.ResearchJournalLock, Token);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var probe = new Probe();
        await using var db = Observe(probe);
        var pending = PinAsync(db, run, ["A"], cancel.Token);
        await probe.Attempt.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await tx.RollbackAsync(Token);
        await CheckRowsAsync(0);
        await using var retry = new ResearchDb(Connection);
        CheckSnapshot(await PinAsync(retry, run, ["A"], Token), "A");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailureAfterInsertRollsBackBeforeRetry(bool cancel)
    {
        var run = await CreateAsync("rollback", Token);
        using var source = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var failure = new InvalidOperationException("after insert");
        await using var db = Observe(new Probe(() =>
        {
            if (!cancel)
            {
                throw failure;
            }
            source.Cancel();
        }));
        var pending = PinAsync(db, run, ["A", "B"], source.Token);
        if (cancel)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        }
        else
        {
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => pending));
        }
        await CheckRowsAsync(0);
        await using var retry = new ResearchDb(Connection);
        CheckSnapshot(await PinAsync(retry, run, ["A", "B"], Token), "A", "B");
        await CheckRowsAsync(1, "A", "B");
    }

    private static async Task WaitForConflictAsync(ResearchDb holder, Task pending, CancellationToken token)
    {
        while (!await holder.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS (SELECT FROM pg_catalog.pg_locks
                WHERE locktype='transactionid' AND NOT granted
                AND pg_backend_pid()=ANY(pg_blocking_pids(pid))) AS "Value"
            """).SingleAsync(token))
        {
            Assert.False(pending.IsCompleted);
            await Task.Delay(10, token);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WriterOutsideJournalCanCommitOrRollBack(bool commit)
    {
        var run = await CreateAsync("race", Token);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var token = limit.Token;
        await using var holder = new ResearchDb(OwnerConnection);
        await using var tx = await holder.Database.BeginTransactionAsync(token);
        var key = Id("A");
        await holder.Database.ExecuteSqlAsync($"INSERT INTO event_versions VALUES ({key}, 'control')", token);
        await using var db = new ResearchDb(Connection);
        var pending = PinAsync(db, run, ["A", "B"], token);
        await WaitForConflictAsync(holder, pending, token);
        if (commit)
        {
            await tx.CommitAsync(token);
        }
        else
        {
            await tx.RollbackAsync(token);
        }
        CheckSnapshot(await pending, "A", "B");
        await using var verify = new ResearchDb(OwnerConnection);
        var versions = await verify.EventVersions.ToDictionaryAsync(x => x.Id, x => x.Body, token);
        Assert.Equal(2, versions.Count);
        Assert.Equal(commit ? "control" : "A", versions[key]);
        Assert.Equal("B", versions[Id("B")]);
        CheckSnapshot(await new ResearchNewsStore(verify).News(run.Id, token), "A", "B");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task JournalSerializesConcurrentPins(bool sameRun)
    {
        var first = await CreateAsync("first", Token);
        var second = sameRun ? first : await CreateAsync("second", Token);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var token = limit.Token;
        await using var holder = new ResearchDb(OwnerConnection);
        await using var tx = await holder.Database.BeginTransactionAsync(token);
        await holder.Database.ExecuteSqlAsync($"INSERT INTO event_versions VALUES ({Id("shared")}, 'shared')", token);
        await using var writer = new ResearchDb(Connection);
        var pending = PinAsync(writer, first, ["shared", "A"], token);
        await WaitForConflictAsync(holder, pending, token);
        var probe = new Probe();
        await using var other = Observe(probe);
        var waiting = PinAsync(other, second, ["shared", "B"], token);
        await probe.Attempt.Task.WaitAsync(token);
        Assert.False(waiting.IsCompleted);
        await tx.RollbackAsync(token);
        CheckSnapshot(await pending, "shared", "A");
        CheckSnapshot(await waiting, "shared", sameRun ? "A" : "B");
        await CheckRowsAsync(sameRun ? 1 : 2, sameRun ? ["shared", "A"] : ["shared", "A", "B"]);
    }
}
