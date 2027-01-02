using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Simulator.Contracts.Studies;
using Simulator.Persistence.Database;
using Xunit;
using static Simulator.Application.Studies.StrategySearch;

namespace Simulator.Postgres.Tests;

public sealed class StrategyRegistryTests : TestDatabase
{
    private static readonly StrategyDecision Passed = new("ok", new(3.4m, 6.2m, 38));
    private static readonly StrategyDecision Failed = new("limit", new(1.9m, 11.6m, 53), Rejected: true);
    private static readonly CalculationTerms Terms = new("H1", "data1", "full", "engine1", 0.1m, 0.02m);

    private static StrategyCandidate Candidate(int n = 1, Guid? parent = null) =>
        new(new("Breakout", "momentum", [new("entry", ["close", "volume"], new() { ["length"] = n })],
            parent, parent.HasValue ? "changed length" : null), Terms);

    private async Task<StrategyJob> CreateAsync(CancellationToken token, string owner = "one", int days = 1)
    {
        var store = Stores().Research;
        var form = new Conditions("SOLUSDT", "LONG", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(days),
            20, 200, 3, 10, 5, 6, 8);
        var created = await store.Create(Guid.NewGuid().ToString("N"), JsonSerializer.SerializeToElement(form),
            form, _ => Task.FromResult("v"), owner: owner, profile: Guid.NewGuid(), token: token);
        var run = created.Run!;
        Assert.NotNull(await store.Change(run, run.Finish(ResearchStatus.Completed) with { Probe = false }, token));
        return new(owner, Guid.Parse(run.Id), "ordinary");
    }

    private static async Task<StrategyLease> CheckAsync(IStrategyRegistry store, StrategyJob job, StrategyCandidate candidate,
        StrategyDecision result, CancellationToken token)
    {
        var lease = await store.ReserveAsync(job, candidate, token);
        Assert.NotNull(lease);
        if (lease.NeedsBuild)
        {
            Assert.True(await store.BuiltAsync(job, lease.AttemptId, token));
        }
        Assert.True(await store.FinishAsync(job, lease.AttemptId, result, token));
        return lease;
    }

    [Fact]
    public async Task OnlyFreshChecksAreCountedAndImprovementsKeepTheirParent()
    {
        var token = TestContext.Current.CancellationToken;
        var a = await CreateAsync(token);
        var b = (await CreateAsync(token)) with { Agent = "alternative" };
        await using var scope = Stores().CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IStrategyRegistry>();
        var first = await CheckAsync(store, a, Candidate(), Failed, token);
        var second = await CheckAsync(store, a, Candidate(2), Passed, token);
        var repeated = new[] { Candidate(), Candidate(2) }.Select(c => c with
        {
            Idea = c.Idea with { Name = "alias", Steps = [c.Idea.Steps[0] with { All = ["volume", "close"] }] },
        }).ToArray();
        var builds = 0;
        var calculations = 0;
        async Task<StrategySelection?> Dispatch(StrategyJob job, StrategyCandidate[] candidates)
        {
            var choice = await NextAsync(store.ReserveAsync, job, candidates, token);
            if (choice != null)
            {
                if (choice.Lease.NeedsBuild)
                {
                    builds++;
                    Assert.True(await store.BuiltAsync(job, choice.Lease.AttemptId, token));
                }
                calculations++;
                Assert.True(await store.FinishAsync(job, choice.Lease.AttemptId, Failed, token));
            }
            return choice;
        }

        foreach (var job in new[] { a, b })
        {
            foreach (var duplicate in repeated)
            {
                Assert.Null(await Dispatch(job, [duplicate]));
                Assert.Equal((0, 0), (builds, calculations));
            }
        }
        var busy = await store.ReserveAsync(a, Candidate(3), token);
        Assert.NotNull(busy);
        Assert.Null(await NextAsync(store.ReserveAsync, b, [.. repeated, Candidate(3)], token));
        Assert.Null(await NextAsync(store.ReserveAsync, b, [Candidate(3)], token));
        var row = Assert.Single(await store.ArchiveAsync("one", token));
        Assert.Equal((2, 1), (row.Checked, row.Rejected));
        Assert.Equal([second.AttemptId, first.AttemptId], row.Cards.Select(c => c.Id));
        var selected = await Dispatch(b, [.. repeated, Candidate(3), Candidate(4, first.VersionId)]);
        Assert.NotNull(selected);
        Assert.Equal(4m, selected.Candidate.Idea.Steps[0].Parameters["length"]);
        Assert.Equal((1, 1), (builds, calculations));
        await CheckAsync(store, b, Candidate(5), Failed, token);
        var rows = await store.ArchiveAsync("one", token);
        Assert.Equal((2, 2), (rows[0].Checked, rows[0].Rejected));
        var child = rows[0].Cards[1];
        Assert.Equal(first.VersionId, child.Idea.ParentId);
        Assert.Equal(2, child.Revision);
        Assert.Equal("changed length", child.Idea.Change);
        Assert.Equal(JsonSerializer.Serialize(row), JsonSerializer.Serialize(rows[1]));
        await using var db = new ResearchDb(Connection);
        Assert.Equal(5, await db.StrategyAttempts.CountAsync(token));
        var empty = await CreateAsync(token);
        Assert.Equal(2, (await store.ArchiveAsync("one", token)).Length);
        await store.NoCandidatesAsync("one", empty.RunId, token);
        await store.NoCandidatesAsync("one", empty.RunId, token);
        Assert.Empty((await store.ArchiveAsync("one", token))[0].Cards);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.NoCandidatesAsync("one", a.RunId, token));
        Assert.Equal(3, (await Stores().Research.Archive("one", token)).Count);
    }

    [Fact]
    public async Task LegacyAdmissionIsNotAnExecutionChange()
    {
        var token = TestContext.Current.CancellationToken;
        var job = await CreateAsync(token);
        var other = await CreateAsync(token, "two");
        var longer = await CreateAsync(token, days: 2);
        await using var left = new ResearchDb(Connection);
        await using var right = new ResearchDb(Connection);
        var store = new StrategyRegistry(left);
        var second = new StrategyRegistry(right);
        StrategyCandidate WithEngine(string version) => Candidate() with { Terms = Terms with { EngineVersion = version } };
        var current = WithEngine("research-1");
        foreach (var source in new[] { 'A', 'B' })
        {
            await CheckAsync(store, job, WithEngine("research-1:" + new string(source, 64)), Passed, token);
        }
        var parallel = await Task.WhenAll(store.ReserveAsync(job, current, token), second.ReserveAsync(job, current, token));
        Assert.All(parallel, lease => Assert.Null(lease));
        Assert.Equal(2, await left.StrategyAttempts.CountAsync(token));
        Assert.Equal(2, (await store.ArchiveAsync(job.Owner, token)).SelectMany(x => x.Cards).Count());
        await CheckAsync(store, longer, current, Passed, token);
        await CheckAsync(store, job, current with { Terms = current.Terms with { FeePercent = 1 } }, Passed, token);
        await CheckAsync(store, other, current, Passed, token);

        var busy = Candidate(2) with { Terms = Terms with { EngineVersion = "research-1:" + new string('C', 64) } };
        Assert.NotNull(await store.ReserveAsync(job, busy, token));
        var pending = busy with { Terms = current.Terms };
        Assert.True((await second.ReservePendingAsync(job, pending, token)).OwnPending);
        Assert.False((await second.ReservePendingAsync(job with { Agent = "another" }, pending, token)).OwnPending);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{}")]
    public async Task InvalidLegacyTermsCannotGrantAReservation(string damaged)
    {
        var token = TestContext.Current.CancellationToken;
        var job = await CreateAsync(token);
        await using var db = new ResearchDb(Connection);
        await using var admin = new ResearchDb(OwnerConnection);
        var store = new StrategyRegistry(db);
        var old = Terms with { EngineVersion = "research-1:" + new string('A', 64) };
        var current = Terms with { EngineVersion = "research-1" };
        await CheckAsync(store, job, Candidate() with { Terms = old }, Passed, token);
        Assert.NotNull(await store.ReserveAsync(job, Candidate(2) with { Terms = old }, token));
        Assert.Equal(2, await admin.StrategyAttempts.ExecuteUpdateAsync(
            update => update.SetProperty(a => a.Terms, damaged), token));

        await using var reopened = new ResearchDb(Connection);
        var restarted = new StrategyRegistry(reopened);
        foreach (var id in new[] { 1, 2 })
        {
            var result = await restarted.ReservePendingAsync(job, Candidate(id) with { Terms = current }, token);
            Assert.Null(result.Lease);
            Assert.False(result.OwnPending);
        }
        Assert.Equal(2, await admin.StrategyAttempts.CountAsync(a => a.Terms == damaged, token));
        Assert.Single(await admin.StrategyAttempts.Where(a => a.Completed).ToArrayAsync(token));
    }

    [Fact]
    public async Task NewConditionsCheckSameVersionAndRetainOriginal()
    {
        var token = TestContext.Current.CancellationToken;
        var a = await CreateAsync(token);
        var b = await CreateAsync(token, days: 2);
        await using var db = new ResearchDb(Connection);
        var store = new StrategyRegistry(db);
        var first = await CheckAsync(store, a, Candidate(), Failed, token);
        var other = await CheckAsync(store, b, Candidate(), Passed, token);
        Assert.False(other.NeedsBuild);
        Assert.Equal(first.VersionId, other.VersionId);
        foreach (var terms in new[] { Terms with { DataVersion = "data2" }, Terms with { FeePercent = 0.01m },
            Terms with { EngineVersion = "engine2" } })
        {
            var next = await CheckAsync(store, a, Candidate() with { Terms = terms }, Passed, token);
            Assert.False(next.NeedsBuild);
            Assert.Equal(first.VersionId, next.VersionId);
        }
        Assert.Equal(5, await db.StrategyAttempts.Select(x => x.ConditionsKey).Distinct().CountAsync(token));
        var cards = (await store.ArchiveAsync(a.Owner, token)).SelectMany(x => x.Cards).ToArray();
        Assert.Equal(5, cards.Length);
        Assert.Equal(Failed, cards.Single(c => c.Id == first.AttemptId).Decision);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task RaceSkipsReservedBeforeWork(bool sameRun, bool built)
    {
        var token = TestContext.Current.CancellationToken;
        var a = await CreateAsync(token);
        var b = (sameRun ? a : await CreateAsync(token)) with { Agent = "alternative" };
        await using var left = new ResearchDb(Connection);
        await using var right = new ResearchDb(Connection);
        await left.Database.OpenConnectionAsync(token);
        await right.Database.OpenConnectionAsync(token);
        if (built)
        {
            await CheckAsync(new StrategyRegistry(left), a, Candidate() with { Terms = Terms with { DataVersion = "old" } }, Passed, token);
        }
        var choices = await Task.WhenAll(NextAsync(new StrategyRegistry(left).ReserveAsync, a, [Candidate(), Candidate(2)], token),
            NextAsync(new StrategyRegistry(right).ReserveAsync, b, [Candidate(), Candidate(2)], token));
        var selected = choices.Select(c => c!).ToArray();
        Assert.Equal([1m, 2m], selected.Select(c => c.Candidate.Idea.Steps[0].Parameters["length"]).Order());
        Assert.Equal(built ? 1 : 2, selected.Count(c => c.Lease.NeedsBuild));
        Assert.Equal(2, await left.StrategyAttempts.CountAsync(x => x.FinishedAt == null, token));
        Assert.Equal(built ? 1 : 0, await left.StrategyAttempts.CountAsync(x => x.Completed, token));
    }

    [Fact]
    public async Task ReopenWithDurableLeaseAndOutcomes()
    {
        var token = TestContext.Current.CancellationToken;
        var job = await CreateAsync(token);
        await using var db = new ResearchDb(Connection);
        var store = new StrategyRegistry(db);
        await CheckAsync(store, job, Candidate(), Passed, token);
        await CheckAsync(store, job with { Agent = "alternative" }, Candidate(2), Failed, token);
        await CheckAsync(store, job, Candidate(3), new("cancel", Cancelled: true), token);
        await CheckAsync(store, job, Candidate(4), new("failure"), token);
        var live = await store.ReserveAsync(job, Candidate(5), token);
        Assert.NotNull(live);
        Assert.True(await store.RenewAsync(job, live.AttemptId, token));
        await using (var reopened = new ResearchDb(Connection))
        {
            var restarted = new StrategyRegistry(reopened);
            var same = await restarted.ReservePendingAsync(job, Candidate(5), token);
            Assert.True(same.OwnPending);
            Assert.Null(same.Lease);
            Assert.False((await restarted.ReservePendingAsync(job with { Agent = "other" }, Candidate(5), token)).OwnPending);
            Assert.False((await restarted.ReservePendingAsync(job, Candidate(5) with
                { Terms = Terms with { Rules = "changed" } }, token)).OwnPending);
            Assert.False((await restarted.ReservePendingAsync(job, Candidate(), token)).OwnPending);
        }
        var after = await db.StrategyAttempts.AsNoTracking().SingleAsync(a => a.Id == live.AttemptId, token);
        Assert.True(after.ExpiresAt > live.ExpiresAt);
        var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true };
        info.ArgumentList.Add(typeof(Program).Assembly.Location);
        info.ArgumentList.Add("--registry-restart");
        info.Environment["REGISTRY_TEST_DB"] = Connection;
        info.Environment["REGISTRY_TEST_JOB"] = JsonSerializer.Serialize(job);
        info.Environment["REGISTRY_TEST_LEASE"] = JsonSerializer.Serialize(live with { ExpiresAt = after.ExpiresAt });
        using var child = Process.Start(info)!;
        await child.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(60), token);
        Assert.Equal(0, child.ExitCode);
        await using var admin = new ResearchDb(OwnerConnection);
        await admin.StrategyAttempts.Where(a => a.Id == live.AttemptId)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.ExpiresAt, a => a.StartedAt), token);
        var other = job with { Agent = "alternative" };
        var replacement = await store.ReserveAsync(other, Candidate(5), token);
        Assert.NotNull(replacement);
        Assert.False(await store.RenewAsync(job, live.AttemptId, token));
        Assert.False(await store.BuiltAsync(job, live.AttemptId, token));
        Assert.False(await store.FinishAsync(job, live.AttemptId, Passed, token));
        Assert.False(await store.FinishAsync(job, replacement.AttemptId, new("cancel", Cancelled: true), token));
        Assert.True(await store.FinishAsync(other, replacement.AttemptId, new("cancel", Cancelled: true), token));
        Assert.NotNull(await store.ReserveAsync(job, Candidate(5), token));
        Assert.NotNull(await store.ReserveAsync(job, Candidate(4), token));
        Assert.NotNull(await store.ReserveAsync(job, Candidate(3), token));
    }

    internal static async Task<int> ChildAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var token = timeout.Token;
        var connection = Environment.GetEnvironmentVariable("REGISTRY_TEST_DB")!;
        var job = JsonSerializer.Deserialize<StrategyJob>(Environment.GetEnvironmentVariable("REGISTRY_TEST_JOB")!)!;
        var live = JsonSerializer.Deserialize<StrategyLease>(Environment.GetEnvironmentVariable("REGISTRY_TEST_LEASE")!)!;
        using var services = new TestStores(connection);
        await using var scope = services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IStrategyRegistry>();
        var db = scope.ServiceProvider.GetRequiredService<ResearchDb>();
        var attempts = await db.StrategyAttempts.OrderBy(a => a.StartedAt).ToArrayAsync(token);
        Assert.Equal(5, attempts.Length);
        Assert.All(attempts, a =>
        {
            Assert.Equal(job.RunId, a.RunId);
            Assert.Equal("momentum", a.Hypothesis);
            Assert.Equal(Terms, JsonSerializer.Deserialize<CalculationTerms>(a.Terms));
        });
        Assert.Equal("alternative", attempts[1].Agent);
        Assert.Equal(new[] { "ok", "limit", "cancel", "failure" }, attempts.Take(4)
            .Select(a => JsonSerializer.Deserialize<StrategyDecision>(a.Outcome!)!.Reason));
        Assert.True(JsonSerializer.Deserialize<StrategyDecision>(attempts[2].Outcome!)!.Cancelled);
        Assert.Equal(live.AttemptId, attempts[4].Id);
        Assert.Equal(job.Agent, attempts[4].Agent);
        Assert.Equal(live.ExpiresAt, attempts[4].ExpiresAt);
        Assert.Null(await store.ReserveAsync(job with { Agent = "other" }, Candidate(5), token));
        var row = Assert.Single(await store.ArchiveAsync(job.Owner, token));
        Assert.Equal(new Conditions("SOLUSDT", "LONG", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1),
            20, 200, 3, 10, 5, 6, 8), row.Form);
        Assert.Equal([Failed, Passed], row.Cards.Select(c => c.Decision));
        Assert.Equal([2m, 1m], row.Cards.Select(c => c.Idea.Steps[0].Parameters["length"]));
        return 0;
    }

    [Fact]
    public async Task CommitFailureRollsBackAndReplayIsIdempotent()
    {
        var token = TestContext.Current.CancellationToken;
        var job = await CreateAsync(token);
        await using var db = new ResearchDb(Connection);
        var store = new StrategyRegistry(db);
        var lease = await store.ReserveAsync(job, Candidate(), token);
        Assert.NotNull(lease);
        Assert.False(await store.FinishAsync(job, lease.AttemptId, Passed, token));
        Assert.True(await store.BuiltAsync(job, lease.AttemptId, token));
        await using var admin = new ResearchDb(OwnerConnection);
        // Ошибка именно при фиксации, когда SQL обновления уже выполнен.
        await admin.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION refuse_finish() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE SQLSTATE '53100'; END; $$;
            CREATE CONSTRAINT TRIGGER reject_finish AFTER UPDATE ON strategy_attempts
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION refuse_finish()
            """, token);
        var error = await Assert.ThrowsAsync<PostgresException>(() => store.FinishAsync(job, lease.AttemptId, Passed, token));
        Assert.Equal("53100", error.SqlState);
        Assert.Empty(await store.ArchiveAsync(job.Owner, token));
        Assert.Null((await admin.StrategyAttempts.AsNoTracking().SingleAsync(token)).FinishedAt);
        await admin.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_finish ON strategy_attempts", token);
        Assert.True(await store.FinishAsync(job, lease.AttemptId, new("failed"), token));
        var retry = await CheckAsync(store, job, Candidate(), Passed, token);
        Assert.False(retry.NeedsBuild);
        Assert.True(await store.FinishAsync(job, retry.AttemptId, Passed, token));
        Assert.False(await store.FinishAsync(job, retry.AttemptId, Failed, token));
        Assert.Null(await store.ReserveAsync(job, Candidate(), token));
        Assert.Equal(1, Assert.Single(await store.ArchiveAsync(job.Owner, token)).Checked);
    }


    [Fact]
    public async Task OwnersAreIndependentAndForeignLinksFailInPostgres()
    {
        var token = TestContext.Current.CancellationToken;
        var a = await CreateAsync(token);
        var b = await CreateAsync(token, "two");
        await using var db = new ResearchDb(Connection);
        var store = new StrategyRegistry(db);
        var first = await store.ReserveAsync(a, Candidate(), token);
        var second = await store.ReserveAsync(b, Candidate(), token);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotEqual(first.VersionId, second.VersionId);
        Assert.False(await store.FinishAsync(b, first.AttemptId, Failed, token));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.RenewAsync(a with { Owner = b.Owner }, first.AttemptId, token));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.ReserveAsync(b, Candidate(2, first.VersionId), token));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.NoCandidatesAsync(b.Owner, a.RunId, token));
        Assert.True(await store.BuiltAsync(a, first.AttemptId, token));
        Assert.True(await store.BuiltAsync(b, second.AttemptId, token));
        Assert.True(await store.FinishAsync(a, first.AttemptId, Passed, token));
        Assert.True(await store.FinishAsync(b, second.AttemptId, Failed, token));
        Assert.Equal(Passed, Assert.Single(Assert.Single(await store.ArchiveAsync(a.Owner, token)).Cards).Decision);
        Assert.Equal(Failed, Assert.Single(Assert.Single(await store.ArchiveAsync(b.Owner, token)).Cards).Decision);
        Assert.Empty(await store.ArchiveAsync("unknown", token));
        await using var admin = new ResearchDb(OwnerConnection);
        // Пытаемся обойти приложение с правами владельца схемы. Обязателен отказ именно внешнего ключа.
        foreach (FormattableString sql in new FormattableString[]
        {
            $"UPDATE strategy_attempts SET run_id={b.RunId} WHERE id={first.AttemptId}",
            $"UPDATE strategy_attempts SET version_id={second.VersionId} WHERE id={first.AttemptId}",
            $"UPDATE strategy_versions SET parent_id={second.VersionId} WHERE id={first.VersionId}",
            $"INSERT INTO strategy_empty SELECT {b.RunId}, account_id, now() FROM strategy_attempts WHERE id={first.AttemptId}",
        })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => admin.Database.ExecuteSqlAsync(sql, token));
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
        }
    }

    [Fact]
    public async Task UpgradeRetainsExistingArchiveWithoutFabricatingSearch()
    {
        var token = TestContext.Current.CancellationToken;
        var a = await CreateAsync(token);
        var store = Stores().Research;
        var before = JsonSerializer.Serialize(await store.Archive(a.Owner, token));
        await using var db = new ResearchDb(OwnerConnection);
        // Откат только новых пустых таблиц этой изолированной БД для проверки перехода с прежней схемы.
        await db.Database.MigrateAsync("20261225190000_Init", token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseAccess.CheckHistoryAsync(db, token));
        await DatabaseAccess.MigrateAsync(OwnerConnection, token);
        await DatabaseAccess.MigrateAsync(OwnerConnection, token);
        Assert.Equal(before, JsonSerializer.Serialize(await Stores().Research.Archive(a.Owner, token)));
        Assert.Empty(await new StrategyRegistry(db).ArchiveAsync(a.Owner, token));
        await db.Database.ExecuteSqlRawAsync("REVOKE INSERT ON strategy_versions FROM research_app", token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseAccess.CheckHistoryAsync(db, token));
    }


    [Theory]
    [InlineData(true, "ALTER TABLE research_parameters RENAME sensitivity TO obsolete")]
    [InlineData(true, "REVOKE SELECT ON research_parameters FROM research_app")]
    [InlineData(false, "ALTER TABLE strategy_attempts DROP COLUMN terms")]
    [InlineData(false, "GRANT UPDATE (definition) ON strategy_versions TO research_app")]
    [InlineData(false, "GRANT UPDATE (terms) ON strategy_attempts TO research_app")]
    [InlineData(false, "ALTER TABLE strategy_attempts DROP CONSTRAINT strategy_outcome")]
    [InlineData(false, "DROP INDEX active_strategy")]
    [InlineData(false, "DROP INDEX \"IX_strategy_attempts_account_id_version_id_conditions_key\"")]
    [InlineData(false, "ALTER TABLE strategy_attempts DROP CONSTRAINT \"FK_strategy_attempts_research_runs_account_id_run_id\"")]
    public async Task DamagedSchemaRefusedBeforeMigration(bool previous, string damage)
    {
        var token = TestContext.Current.CancellationToken;
        var job = await CreateAsync(token);
        await using var db = new ResearchDb(OwnerConnection);
        var run = await db.ResearchRuns.AsNoTracking().SingleAsync(r => r.Id == job.RunId, token);
        if (previous)
        {
            await db.Database.MigrateAsync("20261225190000_Init", token);
        }
        // Только фиксированные повреждения каталога в одноразовой БД.
        await db.Database.ExecuteSqlRawAsync(damage, token);
        var before = (await db.Database.GetAppliedMigrationsAsync(token)).ToArray();
        await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseAccess.MigrateAsync(OwnerConnection, token));
        Assert.Equal(before, await db.Database.GetAppliedMigrationsAsync(token));
        var after = await db.ResearchRuns.AsNoTracking().SingleAsync(r => r.Id == job.RunId, token);
        Assert.Equal(JsonSerializer.Serialize(run), JsonSerializer.Serialize(after));
        if (previous)
        {
            Assert.True(await db.Database.SqlQueryRaw<bool>("""
                SELECT to_regclass('public.strategy_versions') IS NULL AS "Value"
                """).SingleAsync(token));
        }
    }

    [Fact]
    public async Task JournalRecordsDecisionsWithoutCandidateText()
    {
        var token = TestContext.Current.CancellationToken;
        var job = await CreateAsync(token);
        await using var db = new ResearchDb(Connection);
        var capture = new Capture();
        var store = new StrategyRegistry(db, capture);
        await CheckAsync(store, job, Candidate(), Passed, token);
        Assert.Null(await store.ReserveAsync(job, Candidate(), token));
        Assert.NotNull(await store.ReserveAsync(job, Candidate(2), token));
        Assert.Null(await store.ReserveAsync(job, Candidate(2), token));
        Assert.All(capture.Events, message =>
        {
            Assert.Contains(job.RunId.ToString(), message);
            Assert.DoesNotContain("Breakout", message);
            Assert.DoesNotContain("momentum", message);
            Assert.DoesNotContain(job.Agent, message);
        });
        Assert.Equal(["Reserved", "Built", "Accepted", "Duplicate", "Reserved", "Busy"],
            capture.Events.Chunk(2).Select(pair =>
            {
                Assert.EndsWith("Started", pair[0]);
                Assert.Equal(pair[0].Split(' ')[1], pair[1].Split(' ')[1]);
                return pair[1].Split(' ')[^1];
            }));
    }

    private sealed class Capture : Microsoft.Extensions.Logging.ILogger<StrategyRegistry>
    {
        public List<string> Events { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId,
            TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Events.Add(formatter(state, exception));
    }
}
