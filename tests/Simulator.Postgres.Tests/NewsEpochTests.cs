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
