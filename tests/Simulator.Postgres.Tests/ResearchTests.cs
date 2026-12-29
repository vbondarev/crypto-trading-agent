using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Simulator.Persistence.Database;
using Simulator.Persistence.Seeding;
using Simulator.Application.Studies;
using Simulator.Contracts.Studies;
using Xunit;
using Simulator.Application.Storage.CandleHistory;

namespace Simulator.Postgres.Tests;

public sealed class ResearchTests : TestDatabase
{
    private static readonly JsonElement Body = JsonSerializer.Deserialize<JsonElement>("""
        {"symbol":"SOLUSDT","side":"LONG","start":"2024-01-01T00:00+03:00","end":"2024-01-01T00:01+03:00",
         "margin":"Cross","deposit":50,"capital":500,"leverage":5,"reinvest":50,"gain":10,"loss":10,"sensitivity":20}
        """);

    [Fact]
    public async Task RepeatedMigrationAndSeedKeepStoredResearch()
    {
        var token = TestContext.Current.CancellationToken;
        var store = Stores().Research;
        var created = await store.Create("restart", Body, Conditions.Parse(Body, []), _ => Task.FromResult("v"), token: token);
        var id = created.Run!.Id;
        var before = await store.Read(id, token);
        Assert.NotNull(before);
        await DatabaseAccess.MigrateAsync(OwnerConnection, token);
        await using var db = new ResearchDb(OwnerConnection);
        await DirectoryInitializer.InitializeAsync(db, Fixture.Files(), NullLogger.Instance, token);
        Assert.Equal(["20261225190000_Init", "20261229191721_StrategyRegistry"], await db.Database.GetAppliedMigrationsAsync(token));
        var after = await Stores().Research.Read(id, token);
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(after));
    }

    [Fact]
    public async Task EarlyExitReleasesOnlyHistoryConnection()
    {
        var token = TestContext.Current.CancellationToken;
        var history = Stores(new Npgsql.NpgsqlConnectionStringBuilder(Connection) { MaxPoolSize = 1, Timeout = 3 }.ConnectionString);
        var first = new Minute("BTCUSDT", 0, 60000, 61000, 1, 2, 1, 1, 0, ResearchContract.Source);
        var next = new Minute("BTCUSDT", 60000, 120000, 121000, 1, 2, 1, 1, 0, ResearchContract.Source);
        await history.Importer.Import([JsonSerializer.Serialize(first), JsonSerializer.Serialize(next)], token);
        var revision = await history.Reader.Revision(token);
        await using (var stream = history.Reader.Read(first.Symbol, 0, 120000, revision, token).GetAsyncEnumerator(token))
        {
            Assert.True(await stream.MoveNextAsync());
            Assert.Equal(first, stream.Current);
        }
        Assert.Equal(revision, await history.Reader.Revision(token));
    }

    [Fact]
    public async Task RegistrationAndBtcImportHaveIndependentLocks()
    {
        var token = TestContext.Current.CancellationToken;
        var store = Stores().Research;
        var history = Stores();
        var first = new Minute("BTCUSDT", 0, 60000, 61000, 1.00000000000001m, 2, 1, 1, 0, ResearchContract.Source);
        var registration = store.Create("start", Body, Conditions.Parse(Body, []), _ => Task.FromResult("v"), token: token);
        var import = history.Importer.Import([JsonSerializer.Serialize(first)], token);
        await Task.WhenAll(registration, import);
        Assert.Equal(202, (await registration).Status);
        Assert.Equal(first, await history.Reader.Read(first.Symbol, 0, 60000, long.MaxValue, token).SingleAsync(token));
    }

    [Fact]
    public async Task OwnersShareKeysButNeverTheirEvents()
    {
        var token = TestContext.Current.CancellationToken;
        var form = Conditions.Parse(Body, []);
        var store = Stores().Research;
        var attempts = await Task.WhenAll(Enumerable.Range(0, 8).Select(async i =>
            await store.Create("same", Body, form, _ => Task.FromResult("bundle"), owner: i % 2 == 0 ? "one" : "two", profile: Guid.NewGuid(), token: token)));
        Assert.All(attempts, a => Assert.Equal(202, a.Status));
        Assert.Equal(2, attempts.Select(a => a.Run!.Id).Distinct().Count());
        await Assert.ThrowsAsync<Microsoft.EntityFrameworkCore.DbUpdateException>(() =>
            store.Change(attempts[0].Run!, attempts[0].Run! with { State = ResearchStatus.Completed }, token));
        var active = await store.ActiveRuns(token);
        Assert.Equal(2, active.Count);
        var original = (await store.Latest("one", token: TestContext.Current.CancellationToken))!;
        var second = (await store.Latest("two", token: TestContext.Current.CancellationToken))!;
        var mark = await store.LatestVersion(token: TestContext.Current.CancellationToken);
        await Task.WhenAll(active.Select(async r => (await store.Change(r, r.Id == original.Id
            ? r.Finish(ResearchStatus.Cancelled) : r with { Stage = 2 }, token))));
        var restarted = Stores().Research;
        Assert.Equal(second.Id, Assert.Single((await restarted.ActiveRuns(token: TestContext.Current.CancellationToken))).Id);
        Assert.Equal(original.Id, Assert.Single((await restarted.Changes(mark, "one", token: TestContext.Current.CancellationToken))).Id);
        Assert.Equal(second.Id, Assert.Single((await restarted.Changes(mark, "two", token: TestContext.Current.CancellationToken))).Id);
        var events = (await restarted.Changes(mark, "one", token)).Concat(await restarted.Changes(mark, "two", token));
        Assert.Equal(new[] { mark + 1, mark + 2 }, events.Select(c => c.Version).Order());
        await Assert.ThrowsAsync<ArgumentNullException>(() => restarted.Archive(null!, token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => restarted.Changes(mark, null!, token));
        Assert.Equal(409, (await restarted.Create("same", JsonSerializer.SerializeToElement(1), form, _ => Task.FromResult("v"), owner: "one", token: TestContext.Current.CancellationToken)).Status);
    }

    [Fact]
    public async Task GapsUseLastValidRevisionAfterRestart()
    {
        var history = Stores();
        var first = new Minute("SOLUSDT", 0, 60000, 61000, 1, 2, 1, 1, 0, ResearchContract.Source);
        Task Insert(Minute item) => history.Importer.Import([JsonSerializer.Serialize(item)], token: TestContext.Current.CancellationToken);
        await Insert(first);
        await Insert(first with { Opened = 120000, Closed = 180000, Available = 180000 });
        var version = await history.Reader.Revision(token: TestContext.Current.CancellationToken);
        await Insert(first with { Volume = null });
        var recovered = Stores().Reader;
        var token = TestContext.Current.CancellationToken;
        async Task<(long, long)[]> Missing(long revision) =>
            await CandleCoverage.Gaps(recovered.Read(first.Symbol, 0, 240000, revision, token), 0, 240000, token).ToArrayAsync(token);
        Assert.Equal([(60000L, 120000L), (180000L, 240000L)], await Missing(version));
        Assert.Equal([(0L, 120000L), (180000L, 240000L)], await Missing(long.MaxValue));
        await Insert(first);
        Assert.Equal(await Missing(version), await Missing(long.MaxValue));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await recovered.Read(first.Symbol, 0, 240000, version, new(true)).ToArrayAsync(token));
    }

    [Theory]
    [InlineData("SOLUSDT")]
    [InlineData("BTCUSDT")]
    [InlineData("ETHUSDT")]
    public async Task HistoryUsesOnlyVersionsKnownAtTheCutoff(string symbol)
    {
        var history = Stores();
        var first = new Minute(symbol, 0, 60000, 62000, 1, 2, 1, 1, 0, ResearchContract.Source);
        Task Add(long time, decimal volume) => history.Importer.Import([JsonSerializer.Serialize(first with { Available = time, Volume = volume })], token: TestContext.Current.CancellationToken);
        await Add(62000, 0);
        await Add(90000, 3);
        var revision = await history.Reader.Revision(token: TestContext.Current.CancellationToken);
        await Add(125000, 99);
        var token = TestContext.Current.CancellationToken;
        async Task<Minute[]> Read(long end, long? decision = null, long version = long.MaxValue) =>
            await history.Reader.Read(symbol, 0, 60000, version, token, end, decision).ToArrayAsync(token);
        Assert.Empty(await Read(120000, 62000));
        Assert.Equal(0, Assert.Single(await Read(120000, 90000)).Volume);
        Assert.Equal(3, Assert.Single(await Read(120000, 90001)).Volume);
        Assert.Equal(3, Assert.Single(await Read(120000)).Volume);
        Assert.Equal(0, Assert.Single(await Read(60000)).Volume);
        Assert.Equal(3, Assert.Single(await Read(180000, null, revision)).Volume);
        Assert.Equal(99, Assert.Single(await Read(180000)).Volume);
    }

    [Fact]
    public async Task PageScopeAndSupplementsSurviveRestart()
    {
        var history = Stores();
        var store = Stores().Research;
        var run = (await store.Create("page", Body, Conditions.Parse(Body, []), _ => Task.FromResult("v"), token: TestContext.Current.CancellationToken)).Run!;
        var session = (await store.Change(run, run with { Session = "active", ContextRead = true }, token: TestContext.Current.CancellationToken))!;
        var id = session.Id;
        await history.Pages.RecordPage(id, "filter", null, """{"next":"cursor"}""", session, TestContext.Current.CancellationToken);
        await history.Pages.Pin(id, "BTCUSDT", 60000, 120000, 5, "digest", TestContext.Current.CancellationToken, session);
        await Assert.ThrowsAsync<Microsoft.EntityFrameworkCore.DbUpdateException>(() =>
            history.Pages.Pin(id, "BTCUSDT", 0, 120000, 6, "other", TestContext.Current.CancellationToken, session));
        var token = TestContext.Current.CancellationToken;
        Assert.NotNull(await store.Change(session, session with { Cancelling = true }, token));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            history.Pages.Pin(id, "BTCUSDT", 120000, 180000, 6, "late", token, session));
        await Assert.ThrowsAsync<InvalidDataException>(() => history.Pages.RecordPage(id, "late", null, "{}", session, token));
        var copy = Stores().Pages;
        Assert.Equal(3, (await copy.Parts(id, "BTCUSDT", 0, 180000, token: TestContext.Current.CancellationToken)).Count());
        Assert.Equal(5, (await copy.Pinned(id, "BTCUSDT", 60000, 120000, token: TestContext.Current.CancellationToken)));
        Assert.Null((await copy.Page("other", "filter", "cursor", true, token: TestContext.Current.CancellationToken)));
        Assert.Null((await copy.Page(id, "changed", "cursor", true, token: TestContext.Current.CancellationToken)));
        Assert.Equal("""{"next":"cursor"}""", (await copy.Page(id, "filter", "cursor", true, token: TestContext.Current.CancellationToken)));
    }

    [Fact]
    public async Task OwnerIsolation()
    {
        var store = Stores().Research;
        var conditions = Conditions.Parse(Body, []);
        var legacy = (await store.Create("same", Body, conditions, _ => Task.FromResult("bundle"), token: TestContext.Current.CancellationToken)).Run!;
        Assert.Null((await store.Access(legacy.Id, token: TestContext.Current.CancellationToken)));
        Assert.Null((await store.Latest("alice", token: TestContext.Current.CancellationToken)));
        await store.Change(legacy, legacy.Finish(ResearchStatus.Checked), token: TestContext.Current.CancellationToken);
        var profile = Guid.NewGuid();
        var first = (await store.Create("same", Body, conditions, _ => Task.FromResult("bundle"), owner: "alice", profile: profile, token: TestContext.Current.CancellationToken)).Run!;
        Assert.Equal(("alice", profile), (await store.Access(first.Id, token: TestContext.Current.CancellationToken))!.Value);
        Assert.Null((await store.Latest("bob", token: TestContext.Current.CancellationToken)));
        Assert.Equal(409, (await store.Create("other", Body, conditions, _ => Task.FromResult("bundle"), owner: "alice", profile: Guid.NewGuid(), token: TestContext.Current.CancellationToken)).Status);
        Assert.Equal(202, (await store.Create("same", Body, conditions, _ => Task.FromResult("bundle"), owner: "bob", token: TestContext.Current.CancellationToken)).Status);
        Assert.Equal(2, (await store.ActiveRuns(token: TestContext.Current.CancellationToken)).Count);
        Assert.All((await store.Changes(0, "alice", token: TestContext.Current.CancellationToken)), c => Assert.Equal(first.Id, c.Id));
        await store.Change(first, first.Finish(ResearchStatus.Checked), token: TestContext.Current.CancellationToken);
        var second = (await store.Create("same", Body, conditions, _ => Task.FromResult("bundle"), owner: "bob", token: TestContext.Current.CancellationToken)).Run!;
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(first.Id, (await store.Latest("alice", token: TestContext.Current.CancellationToken))!.Id);
        Assert.Equal(second.Id, (await store.Latest("bob", token: TestContext.Current.CancellationToken))!.Id);
        Assert.Equal(first.Id, (await store.Create("same", Body, conditions, _ => Task.FromResult("bundle"), owner: "alice", token: TestContext.Current.CancellationToken)).Run!.Id);
    }

    [Fact]
    public async Task StartUsesInstructionProvider()
    {
        var store = Stores().Research;
        var service = new ResearchService(store, new UnavailableInstructions());
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.Start("test", Body, [], token: TestContext.Current.CancellationToken));
        Assert.Null((await store.Read(token: TestContext.Current.CancellationToken)));
    }

    [Fact]
    public async Task SingleWriterAndReplay()
    {
        var store = Stores().Research;
        var errors = new Dictionary<string, string[]>();
        var form = Conditions.Parse(Body, errors);
        Assert.Empty(errors);
        var attempts = await Task.WhenAll(new[] { "a", "b" }.Select(async key =>
            (key, result: (await store.Create(key, Body, form, _ => Task.FromResult("bundle"), token: TestContext.Current.CancellationToken)))));
        var accepted = Assert.Single(attempts, a => a.result.Status == 202);
        Assert.Single(attempts, a => a.result.Status == 409);
        var run = accepted.result.Run!;
        Assert.Equal(run.Id, (await store.Create(accepted.key, Body, form, _ => throw new Exception(), token: TestContext.Current.CancellationToken)).Run!.Id);
        Assert.Equal(409, (await store.Create(accepted.key, JsonSerializer.SerializeToElement(1), form, _ => Task.FromResult(string.Empty), token: TestContext.Current.CancellationToken)).Status);
        Assert.NotNull((await store.Change(run, run with { Cancelling = true }, token: TestContext.Current.CancellationToken)));
        Assert.Null((await store.Change(run, run.Finish(ResearchStatus.Completed), token: TestContext.Current.CancellationToken)));
        Assert.True((await Stores().Research.Read(token: TestContext.Current.CancellationToken))!.Cancelling);
        Assert.Empty((await store.Archive("fixture", token: TestContext.Current.CancellationToken)));
    }

    [Theory]
    [InlineData("SOLUSDT")]
    [InlineData("BTCUSDT")]
    [InlineData("ETHUSDT")]
    public async Task HistoryCoverage(string symbol)
    {
        var store = Stores().Research;
        var history = Stores();
        var form = Conditions.Parse(Body, []);
        var run = (await store.Create("key", Body, form, _ => Task.FromResult("version"), token: TestContext.Current.CancellationToken)).Run!;
        var start = form.Start.ToUnixTimeMilliseconds();
        var bar = new Minute(symbol, start, start + 60000, start + 61000, 1, 2, 1, 2, 0, "Bybit linear 1m");
        Task Import(Minute item) => history.Importer.Import([JsonSerializer.Serialize(item)], token: TestContext.Current.CancellationToken);
        foreach (var other in run.Instruments().Where(s => s != symbol))
        {
            await Import(bar with { Symbol = other });
        }

        Assert.Contains(symbol, (await history.Preparation.Prepare(run, TestContext.Current.CancellationToken)).Reason);
        await Import(bar);
        var ready = await history.Preparation.Prepare(run, TestContext.Current.CancellationToken);
        Assert.NotNull(ready.Warning);
        Assert.NotNull(ready.DataVersion);
        await store.Change(run, ready, token: TestContext.Current.CancellationToken);
        foreach (var bad in new[] { bar with { Volume = null }, bar with { Low = 3 }, bar with { Closed = start },
            bar with { Available = long.MaxValue }, bar with { Source = "other" } })
        {
            if (bad.Low == 3 || bad.Closed == start)
            {
                await Assert.ThrowsAsync<Microsoft.EntityFrameworkCore.DbUpdateException>(() => Import(bad));
            }
            else
            {
                await Import(bad);
            }
            Assert.Equal("Недостаточно данных", JsonSerializer.SerializeToElement((await history.Preparation.Prepare(run, TestContext.Current.CancellationToken))).GetProperty("State").GetString());
            Assert.Equal(ready.DataVersion, (await store.Read(token: TestContext.Current.CancellationToken))!.DataVersion);
        }
    }

    [Fact]
    public async Task DamagedCandleReleasesTheSlot()
    {
        var store = Stores().Research;
        var form = Conditions.Parse(Body, []);
        var run = (await store.Create("one", Body, form, _ => Task.FromResult("test"), token: TestContext.Current.CancellationToken)).Run!;
        await Assert.ThrowsAsync<JsonException>(() => Stores().Importer.Import(["{"], token: TestContext.Current.CancellationToken));
        var failed = (await store.Change(run, (await Stores().Preparation.Prepare(run, TestContext.Current.CancellationToken)), token: TestContext.Current.CancellationToken))!;
        Assert.False(failed.Active);
        Assert.Null(failed.Session);
        Assert.Contains("SOLUSDT", failed.Reason);
        Assert.Contains("пропуск", failed.Reason);
        Assert.Equal(202, (await store.Create("two", Body, form, _ => Task.FromResult("test"), token: TestContext.Current.CancellationToken)).Status);
    }

}
