using Simulator.DatabaseHosting.Extensions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Simulator.Application.Storage.News;
using Simulator.Application.Studies;
using Simulator.Contracts.Studies;
using Simulator.Persistence.Database;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed class NewsEpochTests : TestDatabase
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static NewsDay Page(int start, int count)
    {
        var versions = Enumerable.Range(start, count).Select(i =>
        {
            var item = new Publication("Fed", $"https://example.org/{i}", $"Title {i}", "Release", "Fed", i);
            var id = ResearchProtocol.Hash(JsonSerializer.Serialize(item, ResearchProtocol.Json));
            return new Publication.Revision(id, item, i, i, "test");
        }).ToArray();
        return new([.. versions], [.. versions.Select(v => new NewsDay.Claim(v.Id, v.Id, "Fed", v.Item.Title,
            "topic", "event", v.Observed, v.Available, null, false))],
            [new(start, start + count, start, start + 100, true, "ok", 1, count)]);
    }

    private async Task<(NewsSelection Selection, Guid Revision)> SelectAsync()
    {
        var selection = await Stores().News.SelectNewsAsync("ETHUSDT", Token);
        return (selection, selection.Channels.Single(c => c.Id == "Fed").Revision);
    }

    [Theory]
    [InlineData(10, 11, 3)]
    [InlineData(11, 10, 4)]
    [InlineData(10, 10, 3)]
    public async Task OnlyStrictlyEarlierFactsAdvanceEpochInInputOrder(long first, long second, long epoch)
    {
        var (selection, revision) = await SelectAsync();
        var page = Page(1, 1);
        var a = page.Facts.Single() with { Available = first, Action = "первая", Supersedes = "prior" };
        var b = a with { Available = second, Action = "other", Withdrawn = true };
        await using var db = new ResearchDb(Connection);
        var writer = new PublicNewsStore(db);
        Task<long?> Write(params NewsDay.Claim[] facts) =>
            writer.RecordDayAsync(revision, selection.Generation, page with { Facts = [.. facts] }, Token);

        Assert.Equal(epoch, await Write(a, b));
        Assert.Equal(epoch, await writer.NewsEpochAsync(revision, selection.Generation, Token));
        Assert.Equal(epoch, await Write(b, a));
        var earlier = a with { Available = 9 };
        Assert.Equal(epoch + 1, await Write(earlier, earlier));
        var expected = second < first ? new[] { earlier, b, a } : [earlier, a];
        var rows = await db.NewsFacts.OrderBy(x => x.Available).ToArrayAsync(Token);
        Assert.Equal(expected, rows.Select(x => new NewsDay.Claim(x.Id, x.PublicationId, x.Author, x.Action,
            x.Scope, x.Phase, x.PhaseAt, x.Available, x.Supersedes, x.Withdrawn)).ToArray());
        Assert.All(rows, x => Assert.Equal(revision, x.Revision));
        Assert.Equal(rows.Select(x => x.FactBytes).ToArray(), await db.Database.SqlQuery<int>($"""
            SELECT octet_length(ROW(revision,id,publication_id,phase_at,available,author,action,scope,
                phase,supersedes,withdrawn)::text) AS "Value" FROM news_facts ORDER BY available
            """).ToArrayAsync(Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EveryFactRequiresTimelyEvidenceInThisPage(bool reverse)
    {
        var (selection, revision) = await SelectAsync();
        var page = Page(1, 2);
        var v = page.Versions[0];
        var late = v with { Available = 2, Observed = 2 };
        var fact = page.Facts[0];
        await using var db = new ResearchDb(Connection);
        var writer = new PublicNewsStore(db);
        Task<long?> Write(params Publication.Revision[] versions) =>
            writer.RecordDayAsync(revision, selection.Generation, new([.. versions], [fact, fact], []), Token);

        Assert.Equal(3L, await Write(reverse ? [late, v] : [v, late]));
        await Assert.ThrowsAsync<InvalidDataException>(() => Write());
        await Assert.ThrowsAsync<InvalidDataException>(() => Write(late));
        await Assert.ThrowsAsync<InvalidDataException>(() => Write(page.Versions[1] with { Observed = 1, Available = 1 }));
        await Assert.ThrowsAsync<InvalidDataException>(() => Write(v with { Available = 2 }));
        await Assert.ThrowsAsync<InvalidDataException>(() => Write(v with { Id = page.Versions[1].Id }));
        var invalid = fact with { Evidence = page.Versions[1].Id, Available = 3 };
        await Assert.ThrowsAsync<InvalidDataException>(() => writer.RecordDayAsync(revision, selection.Generation,
            new([v], [fact, invalid], []), Token));
        Assert.Equal(3L, await writer.NewsEpochAsync(revision, selection.Generation, Token));
        Assert.Single(await db.NewsFacts.ToArrayAsync(Token));
        Assert.Single(await db.PublicationVersions.ToArrayAsync(Token));
    }

    [Fact]
    public async Task FactHistorySurvivesLargePagesAndRepeatedKeys()
    {
        var (selection, revision) = await SelectAsync();
        var page = Page(1, 1);
        var first = page.Facts.Single() with { Available = 4 };
        var duplicate = first with { Action = "ignored" };
        var earlier = first with { Available = 3, Action = new string('я', 524288) };
        var input = page with
        {
            Facts = [.. Enumerable.Repeat(first, 256), duplicate, earlier, duplicate, first with { Id = "another" }],
        };
        var store = Stores().Archive;
        Assert.Equal(5L, await store.RecordDayAsync(revision, selection.Generation, input, Token));
        Assert.Equal(5L, await store.RecordDayAsync(revision, selection.Generation, input, Token));
        await using var db = new ResearchDb(Connection);
        Assert.Equal(3, await db.NewsFacts.CountAsync(Token));
        var actions = await db.NewsFacts.Where(x => x.Id == first.Id).OrderBy(x => x.Available)
            .Select(x => x.Action).ToArrayAsync(Token);
        Assert.Equal(new[] { earlier.Action, first.Action }, actions);
    }

    [Fact]
    public async Task CancellationAfterFactInsertRollsBackAndAllowsRetry()
    {
        var (selection, revision) = await SelectAsync();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var options = new DbContextOptionsBuilder<ResearchDb>().UseNpgsql(Connection)
            .LogTo((id, _) => id == RelationalEventId.CommandExecuted, e =>
            {
                var command = ((CommandExecutedEventData)e).Command;
                if (command.CommandText.Contains("INSERT INTO news_facts", StringComparison.Ordinal))
                {
                    cancel.Cancel();
                }
            }).Options;
        await using var db = new ResearchDb(options);
        var writer = new PublicNewsStore(db);
        var page = Page(1, 2);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            writer.RecordDayAsync(revision, selection.Generation, page, cancel.Token));
        await using var reader = new ResearchDb(Connection);
        Assert.False(await reader.NewsFacts.AnyAsync(Token));
        Assert.False(await reader.NewsEvidence.AnyAsync(Token));
        Assert.False(await reader.NewsEpochs.AnyAsync(Token));
        Assert.Equal(5L, await new PublicNewsStore(reader).RecordDayAsync(revision, selection.Generation, page, Token));
    }

    [Fact]
    public async Task InvalidSizeIsRejectedOnlyForRowsReachingTheTable()
    {
        var (selection, revision) = await SelectAsync();
        var page = Page(1, 1);
        Assert.Equal(3L, await Stores().Archive.RecordDayAsync(revision, selection.Generation, page, Token));
        await using var db = new ResearchDb(Connection);
        Task<int> Attempt(long available) => db.Database.ExecuteSqlAsync($"""
            INSERT INTO news_facts(revision,id,publication_id,phase_at,available,author,action,scope,
                phase,supersedes,withdrawn,fact_bytes)
            SELECT revision,id,publication_id,phase_at,{available},author,action,scope,phase,supersedes,withdrawn,0
            FROM news_facts f WHERE f.revision={revision} AND NOT EXISTS
                (SELECT FROM news_facts p WHERE p.revision=f.revision AND p.id=f.id AND p.available<={available})
            """, Token);
        Assert.Equal(0, await Attempt(2));
        var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Attempt(0));
        Assert.Equal("news_facts_metadata", error.ConstraintName);
        Assert.Single(await db.NewsFacts.ToArrayAsync(Token));
        Assert.Equal(3L, await DatabaseAccess.ReadNewsEpochAsync(db, revision, Token));
    }

    private static NewsDay.Scan Interval(int i) => new(i, i + 10, i, i + 20, true, "новость 🌍", 2, 3);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IntervalOrderAndPartialConflictsSurviveBatchBoundaries(bool reverse)
    {
        var (selection, revision) = await SelectAsync();
        await using var db = new ResearchDb(Connection);
        var writer = new PublicNewsStore(db);
        Task<long?> Write(params NewsDay.Scan[] rows) =>
            writer.RecordDayAsync(revision, selection.Generation, new([], [], [.. rows]), Token);
        var a = Interval(1);
        var b = Interval(2);
        var c = b with { Observed = 3 };
        var other = b with { Reason = "other", Pages = 9, Items = 10, Complete = false, Expires = 50 };
        var (first, last) = reverse ? (other, b) : (b, other);
        Assert.Equal(1L, await Write(a));
        Assert.Equal(3L, await Write(a with { Items = 5 }, first, last, c));
        Assert.Equal(3L, await Write(a, last, first, c));
        var range = Enumerable.Range(100, 256).Select(Interval).ToArray();
        var original = range[0];
        Assert.Equal(259L, await Write([.. range, original with { Reason = "late" }]));
        Assert.Equal(259, await db.NewsIntervals.CountAsync(Token));
        Assert.Equal(259L, await writer.NewsEpochAsync(revision, selection.Generation, Token));
        var day = await writer.ReadDayAsync(revision, 259, 0, _ => true, _ => Task.CompletedTask, Token);
        Assert.Equal(new[] { a, first, c }.Concat(range), day!.Coverage);
        var stored = await db.NewsIntervals.SingleAsync(x => x.FromMs == 100, Token);
        Assert.Equal(19, stored.ReasonBytes);
    }

    [Fact]
    public async Task EvenConflictingIntervalsMustPassChecks()
    {
        var (selection, revision) = await SelectAsync();
        var a = Interval(1);
        await using var db = new ResearchDb(Connection);
        var writer = new PublicNewsStore(db);
        await using var reader = new ResearchDb(Connection);
        async Task Reject(params NewsDay.Scan[] scans)
        {
            var day = Page(100, 1) with { Coverage = [.. scans] };
            var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(
                () => writer.RecordDayAsync(revision, selection.Generation, day, Token));
            Assert.Equal("23514", error.SqlState);
            Assert.False(await reader.NewsEvidence.AnyAsync(Token));
            Assert.False(await reader.NewsFacts.AnyAsync(Token));
            Assert.False(await reader.PublicationVersions.AnyAsync(Token));
            Assert.False(await reader.PublicationObservations.AnyAsync(Token));
        }
        var invalid = new[] { a with { Pages = -1 }, a with { Items = -1 } };
        foreach (var bad in invalid)
        {
            await Reject(a, Interval(2), bad);
            await Reject([.. Enumerable.Range(1, 256).Select(Interval), bad]);
        }
        await Reject(a, a with { Until = a.From });
        Assert.False(await reader.NewsIntervals.AnyAsync(Token));
        Assert.False(await reader.NewsEpochs.AnyAsync(Token));
        Assert.Equal(1L, await writer.RecordDayAsync(revision, selection.Generation, new([], [], [a]), Token));
        foreach (var bad in invalid)
        {
            await Reject(Interval(2), bad);
        }
        var metadata = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Database.ExecuteSqlAsync($"""
            INSERT INTO news_intervals(revision,from_ms,to_ms,observed,expires,complete,reason,pages,items,reason_bytes)
            VALUES({revision},1,11,1,21,true,'я',1,1,1) ON CONFLICT DO NOTHING
            """, Token));
        Assert.Equal("23514", metadata.SqlState);
        Assert.Equal("news_intervals_metadata", metadata.ConstraintName);
        Assert.Equal(1, await reader.NewsIntervals.CountAsync(Token));
        Assert.Equal(1L, await writer.NewsEpochAsync(revision, selection.Generation, Token));
        Assert.Equal(259L, await writer.RecordDayAsync(revision, selection.Generation,
            Page(100, 1) with { Coverage = [.. Enumerable.Range(1, 257).Select(Interval)] }, Token));
    }

    [Fact]
    public async Task LimitsSplitCommandsWithoutSplittingTheTransaction()
    {
        var (selection, revision) = await SelectAsync();
        var commands = 0;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var options = new DbContextOptionsBuilder<ResearchDb>().UseNpgsql(Connection)
            .LogTo((id, _) => id == RelationalEventId.CommandExecuted, e =>
            {
                if (((CommandExecutedEventData)e).Command.CommandText.StartsWith("INSERT INTO news_intervals", StringComparison.Ordinal))
                {
                    if (++commands == 1 && !cancel.IsCancellationRequested)
                    {
                        cancel.Cancel();
                    }
                }
            }).Options;
        await using var db = new ResearchDb(options);
        await using var reader = new ResearchDb(Connection);
        var writer = new PublicNewsStore(db);
        var day = Page(1, 1) with { Coverage = [.. Enumerable.Range(1, 513).Select(Interval)] };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            writer.RecordDayAsync(revision, selection.Generation, day, cancel.Token));
        Assert.Equal(1, commands);
        await using (var tx = await db.Database.BeginTransactionAsync(Token))
        {
            Assert.Equal(515L, await writer.RecordInTransactionAsync(revision, selection.Generation, day, Token));
            Assert.False(await reader.NewsIntervals.AnyAsync(Token));
            Assert.False(await reader.NewsEpochs.AnyAsync(Token));
            await tx.RollbackAsync(Token);
        }
        Assert.False(await reader.NewsIntervals.AnyAsync(Token));
        Assert.False(await reader.NewsEpochs.AnyAsync(Token));
        Assert.False(await reader.NewsEvidence.AnyAsync(Token));
        Assert.False(await reader.NewsFacts.AnyAsync(Token));
        Assert.False(await reader.PublicationVersions.AnyAsync(Token));
        Assert.False(await reader.PublicationObservations.AnyAsync(Token));
        foreach (var n in new[] { 255, 256, 257, 513 })
        {
            commands = 0;
            Assert.Equal(n + 2L, await writer.RecordDayAsync(revision, selection.Generation,
                day with { Coverage = [.. day.Coverage.Take(n)] }, Token));
            Assert.Equal((n + 255) / 256, commands);
        }
        long expected = 515;
        foreach (var size in new[] { 1048575, 1048576, 1048577, 1048580 })
        {
            commands = 0;
            var text = new string('a', size - 2);
            var pair = new NewsDay([], [], [Interval(size) with { Reason = text }, Interval(size + 100) with { Reason = "я" }]);
            Assert.Equal(expected += 2, await writer.RecordDayAsync(revision, selection.Generation, pair, Token));
            Assert.Equal(size > 1048576 ? 2 : 1, commands);
            Assert.Equal(text, await reader.NewsIntervals.Where(x => x.FromMs == size).Select(x => x.Reason).SingleAsync(Token));
        }
    }

    [Fact]
    public async Task ConcurrentIntervalWritersCountSharedKeysOnlyOnce()
    {
        var (selection, revision) = await SelectAsync();
        var other = selection.Channels.Single(c => c.Id == "FedAll").Revision;
        Task<long?> Write(Guid id, int start) => Stores().Archive.RecordDayAsync(id, selection.Generation,
            new([], [], [Interval(start), Interval(start + 1)]), Token);
        var results = await Task.WhenAll(Write(revision, 1), Write(revision, 2), Write(other, 1));
        Assert.Equal(new long?[] { 2, 3 }, results.Take(2).Order());
        Assert.Equal(2L, results[2]);
        await using var db = new ResearchDb(Connection);
        Assert.Equal(3, await db.NewsIntervals.CountAsync(x => x.Revision == revision, Token));
        Assert.Equal(2, await db.NewsIntervals.CountAsync(x => x.Revision == other, Token));
    }

    [Fact]
    public async Task EmptyDuplicateOverlappingAndEarlierRowsCountOnlyRealInserts()
    {
        var (selection, revision) = await SelectAsync();
        await using var db = new ResearchDb(Connection);
        var writer = new PublicNewsStore(db);
        Task<long?> Write(NewsDay day) => writer.RecordDayAsync(revision, selection.Generation, day, Token);
        var page = Page(100, 2);
        Assert.Equal(0L, await Write(new([], [], [])));
        Assert.False(await db.NewsEpochs.AnyAsync(Token));
        Assert.Null(await writer.RecordDayAsync(revision, selection.Generation + 1, page, Token));
        Assert.Null(await writer.RecordDayAsync(Guid.NewGuid(), selection.Generation, page, Token));
        Assert.Equal(2L, await Write(page with { Facts = [], Coverage = [] }));
        Assert.Equal(4L, await Write(page with { Coverage = [] }));
        Assert.Equal(5L, await Write(page));
        Assert.Equal(5L, await Write(page));
        Assert.Equal(8L, await Write(Page(101, 2)));
        var later = page.Facts[0] with { Available = 110 };
        Assert.Equal(8L, await Write(page with { Facts = [later] }));
        var early = page.Versions[0] with { Observed = 50, Available = 50 };
        Assert.Equal(10L, await Write(new([early, early], [later with { Available = 50 }], [])));
        Assert.Equal(4, await db.NewsEvidence.CountAsync(Token));
        Assert.Equal(4, await db.NewsFacts.CountAsync(Token));
        Assert.Equal(2, await db.NewsIntervals.CountAsync(Token));
        Assert.Equal(3, await db.PublicationVersions.CountAsync(Token));
        Assert.Equal(4, await db.PublicationObservations.CountAsync(Token));
        Assert.Equal(selection.Generation, await db.NewsDirectory.Select(d => d.Generation).SingleAsync(Token));
    }

    [Fact]
    public async Task WritersSerializeByRevisionButCanSharePublicationAcrossRevisions()
    {
        var (selection, revision) = await SelectAsync();
        var other = selection.Channels.Single(c => c.Id == "FedAll").Revision;
        var writers = new[] { Stores(), Stores(), Stores() };
        var results = await Task.WhenAll(
            writers[0].Archive.RecordDayAsync(revision, selection.Generation, Page(100, 2), Token),
            writers[1].Archive.RecordDayAsync(revision, selection.Generation, Page(101, 2), Token),
            writers[2].Archive.RecordDayAsync(other, selection.Generation, Page(100, 2), Token));
        Assert.Equal(new long?[] { 5, 8 }, results.Take(2).Order());
        Assert.Equal(5L, results[2]);
        await using var db = new ResearchDb(Connection);
        Assert.Equal(3, await db.PublicationVersions.CountAsync(Token));
        Assert.Equal(3, await db.PublicationObservations.CountAsync(Token));
        Assert.Equal(8L, await DatabaseAccess.ReadNewsEpochAsync(db, revision, Token));
        Assert.Equal(5L, await DatabaseAccess.ReadNewsEpochAsync(db, other, Token));
    }

    [Fact]
    public async Task ExistingZeroOverflowAndPendingChangesLeaveContextReusable()
    {
        var (selection, revision) = await SelectAsync();
        await using var db = new ResearchDb(Connection);
        var writer = new PublicNewsStore(db);
        Task<long?> Write() => writer.RecordDayAsync(revision, selection.Generation, Page(100, 1), Token);
        var pending = db.NewsEpochs.Add(new() { Revision = revision, Generation = long.MaxValue });
        await Assert.ThrowsAsync<InvalidOperationException>(Write);
        Assert.Equal(EntityState.Added, pending.State);
        Assert.False(await db.NewsEpochs.AnyAsync(Token));
        await db.SaveChangesAsync(Token);
        await Assert.ThrowsAsync<OverflowException>(Write);
        Assert.Equal(long.MaxValue, await DatabaseAccess.ReadNewsEpochAsync(db, revision, Token));
        Assert.False(await db.NewsIntervals.AnyAsync(Token));
        Assert.False(await db.PublicationVersions.AnyAsync(Token));
        Assert.Equal(1, await db.NewsEpochs.ExecuteUpdateAsync(set => set.SetProperty(e => e.Generation, 0L), Token));
        Assert.Equal(3L, await Write());
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailureBeforeCounterOrAfterUpdateRollsBackAndRetrySucceeds(bool afterUpdate)
    {
        var (selection, revision) = await SelectAsync();
        var armed = true;
        var options = new DbContextOptionsBuilder<ResearchDb>().UseNpgsql(Connection)
            .LogTo((id, _) => id == RelationalEventId.CommandExecuted, e =>
            {
                var sql = ((CommandExecutedEventData)e).Command.CommandText;
                if (armed && sql.StartsWith(afterUpdate ? "UPDATE news_epochs" : "INSERT INTO news_intervals", StringComparison.Ordinal))
                {
                    armed = false;
                    throw new InvalidDataException("Injected failure");
                }
            }).Options;
        await using var db = new ResearchDb(options);
        if (afterUpdate)
        {
            db.NewsEpochs.Add(new() { Revision = revision, Generation = 7 });
            await db.SaveChangesAsync(Token);
        }
        var writer = new PublicNewsStore(db);
        Task<long?> Write() => writer.RecordDayAsync(revision, selection.Generation, Page(1, 1), Token);
        var error = await Assert.ThrowsAsync<InvalidDataException>(Write);
        Assert.Equal("Injected failure", error.Message);
        Assert.Null(db.Database.CurrentTransaction);
        Assert.False(await db.NewsEvidence.AnyAsync(Token));
        Assert.False(await db.NewsIntervals.AnyAsync(Token));
        Assert.False(await db.NewsFacts.AnyAsync(Token));
        Assert.False(await db.PublicationVersions.AnyAsync(Token));
        Assert.Equal(afterUpdate ? 7L : null, await DatabaseAccess.FindNewsEpochAsync(db, revision, Token));
        Assert.Equal(afterUpdate ? 10L : 3L, await Write());
    }

    private static async Task WaitForLockAsync(ResearchDb holder, Task pending)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        while (!await holder.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS (SELECT FROM pg_catalog.pg_locks
                WHERE locktype='advisory' AND classid=232 AND NOT granted
                AND pg_backend_pid()=ANY(pg_blocking_pids(pid))) AS "Value"
            """).SingleAsync(limit.Token))
        {
            Assert.False(pending.IsCompleted);
            await Task.Delay(10, limit.Token);
        }
    }

    [Fact]
    public async Task CancelWhileWaitingForReaderLeavesNoWritesOrLocks()
    {
        var (selection, revision) = await SelectAsync();
        await using var db = new ResearchDb(Connection);
        await using var holder = new ResearchDb(Connection);
        await using var tx = await holder.Database.BeginTransactionAsync(Token);
        await holder.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock_shared(232,hashtext({revision}::text))", Token);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var writer = new PublicNewsStore(db);
        var pending = writer.RecordDayAsync(revision, selection.Generation, Page(1, 1), cancel.Token);
        await WaitForLockAsync(holder, pending);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Null(db.Database.CurrentTransaction);
        Assert.False(await holder.NewsEpochs.AnyAsync(Token));
        Assert.False(await holder.NewsEvidence.AnyAsync(Token));
        Assert.True(await holder.Database.SqlQueryRaw<bool>("SELECT pg_try_advisory_xact_lock(231,1) AS \"Value\"").SingleAsync(Token));
        await tx.RollbackAsync(Token);
        Assert.Equal(3L, await writer.RecordDayAsync(revision, selection.Generation, Page(1, 1), Token));
    }

    [Fact]
    public async Task PinWaitsForWriterThenRejectsStaleSelection()
    {
        var (selection, revision) = await SelectAsync();
        var store = Stores();
        var form = new Conditions("ETHUSDT", "LONG", DateTimeOffset.UnixEpoch, DateTimeOffset.UtcNow, 50, 500, 5, 50, 10, 10, 20);
        var run = (await store.Research.Create("pin", JsonSerializer.SerializeToElement(form), form, _ => Task.FromResult("v"),
            owner: "pin", profile: Guid.NewGuid(), token: Token)).Run!;
        run = (await store.Research.Change(run, run with { ContextRead = true, Sequence = 2, Session = "pin", MarketDigest = "market" }, Token))!;
        await using var db = new ResearchDb(Connection);
        await using var tx = await db.Database.BeginTransactionAsync(Token);
        Assert.Equal(3L, await new PublicNewsStore(db).RecordInTransactionAsync(revision, selection.Generation, Page(1, 1), Token));
        var pending = store.News.PinNews(run, "Fed", [], [], [], "stale", Token, selection);
        await WaitForLockAsync(db, pending);
        await tx.CommitAsync(Token);
        Assert.Null(await pending);
        var current = await store.News.SelectNewsAsync("ETHUSDT", Token);
        Assert.NotNull(await store.News.PinNews(run, "Fed", [], [], [], "current", Token, current));
    }

    [Fact]
    public async Task CounterHasOnlyApprovedGrantsAndNoUserTriggerRemains()
    {
        await using var db = new ResearchDb(Connection);
        await DatabaseAccess.RequireNewsWriterAsync(db, Token);
        Assert.True(await db.Database.SqlQueryRaw<bool>("""
            SELECT NOT EXISTS (SELECT FROM pg_trigger t JOIN pg_class c ON c.oid=t.tgrelid
                WHERE NOT t.tgisinternal AND c.relnamespace='public'::regnamespace)
                AND EXISTS (SELECT FROM pg_trigger WHERE tgisinternal AND tgrelid='news_facts'::regclass)
                AND to_regprocedure('public.news_recorded()') IS NULL
                AND NOT has_schema_privilege('research_app','public','CREATE')
                AND NOT has_table_privilege('research_app','news_epochs','INSERT,UPDATE,DELETE,TRUNCATE,TRIGGER,REFERENCES')
                AND NOT has_column_privilege('research_app','news_epochs','revision','UPDATE')
                AS "Value"
            """).SingleAsync(Token));
        var revision = Guid.NewGuid();
        db.NewsIntervals.Add(new() { Revision = revision, ToMs = 1, Reason = "ok", ReasonBytes = 2 });
        await db.SaveChangesAsync(Token);
        Assert.False(await db.NewsEpochs.AnyAsync(Token));
        db.NewsEpochs.Add(new() { Revision = revision, Generation = 1 });
        await db.SaveChangesAsync(Token);
        Assert.Equal(1, await db.NewsEpochs.ExecuteUpdateAsync(s => s.SetProperty(e => e.Generation, 2L), Token));
        Assert.Equal(2, await DatabaseAccess.ReadNewsEpochAsync(db, revision, Token));
    }

    [Theory]
    [InlineData("ALTER TABLE news_epochs RENAME TO missing_epochs", "отсутствует таблица news_epochs")]
    [InlineData("ALTER TABLE news_evidence RENAME TO missing_evidence", "отсутствует таблица news_evidence")]
    [InlineData("ALTER TABLE news_facts RENAME TO missing_facts", "отсутствует таблица news_facts")]
    [InlineData("ALTER TABLE news_intervals RENAME TO missing_intervals", "отсутствует таблица news_intervals")]
    [InlineData("ALTER TABLE news_epochs RENAME COLUMN revision TO missing_revision", "отсутствует столбец news_epochs.revision")]
    [InlineData("ALTER TABLE news_epochs RENAME COLUMN generation TO missing_generation", "отсутствует столбец news_epochs.generation")]
    [InlineData("REVOKE SELECT ON news_epochs FROM research_app", "нет права SELECT на news_epochs")]
    [InlineData("REVOKE INSERT (revision) ON news_epochs FROM research_app", "нет права INSERT на news_epochs.revision")]
    [InlineData("REVOKE INSERT (generation) ON news_epochs FROM research_app", "нет права INSERT на news_epochs.generation")]
    [InlineData("REVOKE UPDATE (generation) ON news_epochs FROM research_app", "нет права UPDATE на news_epochs.generation")]
    [InlineData("GRANT UPDATE (revision) ON news_epochs TO research_app", "лишнее право UPDATE на news_epochs.revision")]
    [InlineData("GRANT INSERT ON news_epochs TO research_app", "лишнее право INSERT на всю таблицу news_epochs")]
    [InlineData("GRANT UPDATE ON news_epochs TO research_app", "лишнее право UPDATE на всю таблицу news_epochs")]
    [InlineData("GRANT DELETE ON news_epochs TO research_app", "лишнее право DELETE на news_epochs")]
    [InlineData("GRANT TRUNCATE ON news_epochs TO research_app", "лишнее право TRUNCATE на news_epochs")]
    [InlineData("GRANT TRIGGER ON news_epochs TO research_app", "лишнее право TRIGGER на news_epochs")]
    [InlineData("GRANT REFERENCES ON news_epochs TO research_app", "лишнее право REFERENCES на news_epochs")]
    [InlineData("CREATE FUNCTION news_recorded() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RETURN NEW; END'",
        "осталась функция news_recorded()")]
    [InlineData("CREATE TRIGGER private_name AFTER INSERT ON news_facts FOR EACH STATEMENT EXECUTE FUNCTION pg_catalog.suppress_redundant_updates_trigger()",
        "обнаружен пользовательский триггер на таблице материалов новостей")]
    public async Task IncompatibleSchemaWithSameMigrationIdIsRejectedBeforeInsert(string ddl, string reason)
    {
        var (selection, revision) = await SelectAsync();
        await using var owner = new ResearchDb(OwnerConnection);
        await owner.Database.ExecuteSqlRawAsync(ddl, Token);
        var expected = $"Несовместимая схема версий новостей — {reason}. Требуется чистая установка.";
        var migration = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseAccess.MigrateAsync(OwnerConnection, Token));
        Assert.Equal(expected, migration.Message);
        Assert.Equal(expected, HistoryServices.DatabaseStartupDiagnostic(migration));
        Assert.Null(HistoryServices.DatabaseStartupDiagnostic(new InvalidOperationException("private_name")));

        var commands = 0;
        var options = new DbContextOptionsBuilder<ResearchDb>().UseNpgsql(Connection)
            .LogTo((id, _) => id == RelationalEventId.CommandExecuted, _ => commands++).Options;
        await using var db = new ResearchDb(options);
        var check = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseAccess.RequireNewsWriterAsync(db, Token));
        Assert.Equal(1, commands);
        Assert.Equal(expected, check.Message);
        var write = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new PublicNewsStore(db).RecordDayAsync(revision, selection.Generation, Page(1, 1), Token));
        Assert.Equal(expected, write.Message);
        Assert.False(await owner.PublicationVersions.AnyAsync(Token));
        if (!ddl.StartsWith("ALTER TABLE news_epochs", StringComparison.Ordinal))
        {
            Assert.False(await owner.NewsEpochs.AnyAsync(Token));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CounterMustChangeExactlyOnceAndMatchExpectedValue(bool skipUpdate)
    {
        var (selection, revision) = await SelectAsync();
        await using var owner = new ResearchDb(OwnerConnection);
        owner.NewsEpochs.Add(new() { Revision = revision, Generation = 10 });
        await owner.SaveChangesAsync(Token);
        const string skip = "CREATE FUNCTION distort() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RETURN NULL; END'";
        const string change = "CREATE FUNCTION distort() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN NEW.generation := NEW.generation+1; RETURN NEW; END'";
        await owner.Database.ExecuteSqlRawAsync(skipUpdate ? skip : change, Token);
        await owner.Database.ExecuteSqlRawAsync("CREATE TRIGGER distort BEFORE UPDATE ON news_epochs FOR EACH ROW EXECUTE FUNCTION distort()", Token);
        await using var db = new ResearchDb(Connection);
        var writer = new PublicNewsStore(db);
        await Assert.ThrowsAsync<InvalidDataException>(() => writer.RecordDayAsync(revision, selection.Generation, Page(1, 1), Token));
        Assert.False(await db.NewsFacts.AnyAsync(Token));
        Assert.Equal(10, await DatabaseAccess.ReadNewsEpochAsync(db, revision, Token));
        await owner.Database.ExecuteSqlRawAsync("DROP TRIGGER distort ON news_epochs", Token);
        Assert.Equal(13L, await writer.RecordDayAsync(revision, selection.Generation, Page(1, 1), Token));
    }
}
