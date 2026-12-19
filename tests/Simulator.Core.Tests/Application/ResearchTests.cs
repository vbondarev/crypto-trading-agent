using System.Text.Json;
using Simulator.Application.Storage;
using Simulator.Application.Studies;
using Xunit;

namespace Simulator.Core.Tests.Application;

using History = Simulator.Application.Storage.History;

public sealed class ResearchTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory().FullName;
    private static readonly JsonElement Body = JsonSerializer.Deserialize<JsonElement>("""
        {"symbol":"SOLUSDT","side":"LONG","start":"2024-01-01T00:00+03:00","end":"2024-01-01T00:01+03:00",
         "margin":"Cross","deposit":50,"capital":500,"leverage":5,"reinvest":50,"gain":10,"loss":10,"sensitivity":20}
        """);

    [Fact]
    public void GapsUseLastValidRevisionAfterRestart()
    {
        var history = new History(new ResearchStore(root));
        var first = new Minute("SOLUSDT", 0, 60000, 61000, 1, 2, 1, 1, 0, ResearchContract.Source);
        void Insert(Minute item) => history.Import([JsonSerializer.Serialize(item)]);
        Insert(first);
        Insert(first with { Opened = 120000, Closed = 180000, Available = 180000 });
        var version = history.Revision();
        Insert(first with { Volume = null });
        var recovered = new History(new ResearchStore(root));
        var token = TestContext.Current.CancellationToken;
        IEnumerable<(long, long)> Missing(long revision) =>
            History.Gaps(recovered.Read(first.Symbol, 0, 240000, revision, token), 0, 240000);
        Assert.Equal([(60000L, 120000L), (180000L, 240000L)], Missing(version));
        Assert.Equal([(0L, 120000L), (180000L, 240000L)], Missing(long.MaxValue));
        Insert(first);
        Assert.Equal(Missing(version), Missing(long.MaxValue));
        Assert.Throws<OperationCanceledException>(() => recovered.Read(first.Symbol, 0, 240000, version, new(true)).ToArray());
    }

    [Theory]
    [InlineData("SOLUSDT")]
    [InlineData("BTCUSDT")]
    [InlineData("ETHUSDT")]
    public void HistoryUsesOnlyVersionsKnownAtTheCutoff(string symbol)
    {
        var history = new History(new ResearchStore(root));
        var first = new Minute(symbol, 0, 60000, 62000, 1, 2, 1, 1, 0, ResearchContract.Source);
        void Add(long time, decimal volume) => history.Import([JsonSerializer.Serialize(first with { Available = time, Volume = volume })]);
        Add(62000, 0);
        Add(90000, 3);
        var revision = history.Revision();
        Add(125000, 99);
        var token = TestContext.Current.CancellationToken;
        IEnumerable<Minute> Read(long end, long? decision = null, long version = long.MaxValue) =>
            history.Read(symbol, 0, 60000, version, token, end, decision);
        Assert.Empty(Read(120000, 62000));
        Assert.Equal(0, Assert.Single(Read(120000, 90000)).Volume);
        Assert.Equal(3, Assert.Single(Read(120000, 90001)).Volume);
        Assert.Equal(3, Assert.Single(Read(120000)).Volume);
        Assert.Equal(0, Assert.Single(Read(60000)).Volume);
        Assert.Equal(3, Assert.Single(Read(180000, null, revision)).Volume);
        Assert.Equal(99, Assert.Single(Read(180000)).Volume);
    }

    [Fact]
    public void CapacityIncludesTemporaryFiles()
    {
        const long mb = 1024 * 1024;
        Assert.Null(SpaceBudget.Check(1024, 9 * mb, 5 * mb, false));
        Assert.Contains("ещё 1 МиБ", SpaceBudget.Check(1024, 8 * mb, 5 * mb, false));
        Assert.Contains("Временные файлы", SpaceBudget.Check(1024, 9 * mb, 4 * mb, false));
        Assert.Contains("ещё 4 МиБ", SpaceBudget.Check(1024, 10 * mb, 10 * mb, true));
        Assert.Null(SpaceBudget.Check(1024, 14 * mb, 14 * mb, true));
    }

    [Fact]
    public void ClosedHourNeedsEvidenceBeforeDecision()
    {
        var hour = Enumerable.Range(0, 60).Select(i => new Minute("SOLUSDT", i * 60000, (i + 1) * 60000,
            (i + 1) * 60000 + 180000, 1, 2, 1, 2, 1, ResearchContract.Source)).ToArray();
        Assert.Empty(History.Aggregate(hour, 3600000, 3660000));
        Assert.Empty(History.Aggregate(hour, 3600000, 3780000));
        Assert.Equal(60, Assert.Single(History.Aggregate(hour, 3600000, 3840000)).Volume);
        Assert.Empty(History.Aggregate(hour.Skip(1), 3600000, null));
        Assert.Empty(History.Aggregate(hour.Take(59), 3600000, null));
        var last = hour[^1] with { Available = 3602000 };
        Assert.Empty(History.Aggregate([last], 60000, 3600000));
        Assert.Single(History.Aggregate([last], 60000, null));
    }

    [Fact]
    public void PageScopeAndSupplementsSurviveRestart()
    {
        var history = new History(new ResearchStore(root));
        history.RecordPage("run", "filter", null, """{"next":"cursor"}""");
        history.Pin("run", "BTCUSDT", 60000, 120000, 5, "digest");
        var copy = new History(new ResearchStore(root));
        Assert.Equal(3, copy.Parts("run", "BTCUSDT", 0, 180000).Count());
        Assert.Equal(5, copy.Pinned("run", "BTCUSDT", 60000, 120000));
        Assert.Null(copy.Page("other", "filter", "cursor", true));
        Assert.Null(copy.Page("run", "changed", "cursor", true));
        Assert.Equal("""{"next":"cursor"}""", copy.Page("run", "filter", "cursor", true));
    }

    [Fact]
    public void OwnerIsolation()
    {
        var store = new ResearchStore(root);
        var conditions = Conditions.Parse(Body, []);
        var legacy = store.Create("same", Body, conditions, () => "bundle").Run!;
        Assert.Null(store.Access(legacy.Id));
        Assert.Null(store.Latest("alice"));
        store.Change(legacy, legacy.Finish(ResearchStatus.Checked));
        var profile = Guid.NewGuid();
        var first = store.Create("same", Body, conditions, () => "bundle", owner: "alice", profile: profile).Run!;
        Assert.Equal(("alice", profile), store.Access(first.Id)!.Value);
        Assert.Null(store.Latest("bob"));
        Assert.Equal(409, store.Create("same", Body, conditions, () => "bundle", owner: "bob").Status);
        store.Change(first, first.Finish(ResearchStatus.Checked));
        var second = store.Create("same", Body, conditions, () => "bundle", owner: "bob").Run!;
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(first.Id, store.Latest("alice")!.Id);
        Assert.Equal(second.Id, store.Latest("bob")!.Id);
        Assert.Equal(first.Id, store.Create("same", Body, conditions, () => "bundle", owner: "alice").Run!.Id);
    }

    [Fact]
    public void StartUsesInstructionProvider()
    {
        var store = new ResearchStore(root);
        var service = new ResearchService(store, new UnavailableInstructions());
        Assert.Throws<InvalidOperationException>(() => service.Start("test", Body, []));
        Assert.Null(store.Read());
    }

    [Fact]
    public void ContractStates()
    {
        Assert.Equal(new[] { "Подготовка данных", "Недостаточно данных", "Запуск координатора", "Анализ",
            "Восстановление", "Завершено", "Ошибка", "Отменено", "Проверка пройдена", "Рынок завершён" },
            JsonSerializer.Deserialize<string[]>(JsonSerializer.Serialize(Enum.GetValues<ResearchStatus>())));
        Assert.Equal(new[] { "stopping", "stopped", "running", "login", "lost", "done", "limit", "retry", "failed" },
            JsonSerializer.Deserialize<string[]>(JsonSerializer.Serialize(Enum.GetValues<CoordinatorStatus>())));
    }

    [Fact]
    public async Task SingleWriterAndReplay()
    {
        var store = new ResearchStore(root);
        var errors = new Dictionary<string, string[]>();
        var form = Conditions.Parse(Body, errors);
        Assert.Empty(errors);
        var attempts = await Task.WhenAll(new[] { "a", "b" }.Select(key =>
            Task.Run(() => (key, result: store.Create(key, Body, form, () => "bundle")))));
        var accepted = Assert.Single(attempts, a => a.result.Status == 202);
        Assert.Single(attempts, a => a.result.Status == 409);
        var run = accepted.result.Run!;
        Assert.Equal(run.Id, store.Create(accepted.key, Body, form, () => throw new Exception()).Run!.Id);
        Assert.Equal(409, store.Create(accepted.key, JsonSerializer.SerializeToElement(1), form, () => "").Status);
        Assert.NotNull(store.Change(run, run with { Cancelling = true }));
        Assert.Null(store.Change(run, run.Finish(ResearchStatus.Completed)));
        Assert.True(new ResearchStore(root).Read()!.Cancelling);
        Assert.Empty(store.Archive());
    }

    [Fact]
    public void RecoveryAndStopKeepCheckpoint()
    {
        var run = new Research("job", Conditions.Parse(Body, []), "hash", 1)
        {
            Session = "session", Generation = 3, ContextRead = true, DataVersion = "snapshot",
        };
        var next = ResearchTransitions.Transition(run, new(CoordinatorStatus.Lost));
        Assert.Null(next.Session);
        Assert.False(next.ContextRead);
        Assert.Equal(4, next.Generation);
        Assert.Equal("snapshot", next.DataVersion);
        var time = DateTimeOffset.UtcNow.AddMinutes(2);
        var waiting = ResearchTransitions.Transition(run, new(CoordinatorStatus.Limit, time));
        Assert.Equal(time, waiting.RetryAt);
        Assert.Null(ResearchTransitions.Transition(waiting, new(CoordinatorStatus.Login)).RetryAt);
        var pending = waiting with { Cancelling = true };
        Assert.Equal(pending, ResearchTransitions.Transition(pending, new(CoordinatorStatus.Done)));
        var stopped = ResearchTransitions.Transition(pending, new(CoordinatorStatus.Stopped));
        Assert.False(stopped.Active);
        Assert.Equal("Отменено", JsonSerializer.SerializeToElement(stopped).GetProperty("State").GetString());
    }

    [Fact]
    public void FieldValidation()
    {
        var errors = new Dictionary<string, string[]>();
        Conditions.Parse(JsonSerializer.SerializeToElement(new { symbol = "../", deposit = 0, leverage = 6 }), errors);
        foreach (var name in new[] { "symbol", "deposit", "leverage", "margin", "side", "end", "start" })
        {
            Assert.True(errors.ContainsKey(name));
        }
    }

    [Fact]
    public async Task ImmutableInstructions()
    {
        var path = Path.Combine(root, "image");
        var archive = Path.Combine(root, "archive");
        var source = new Instructions(path, archive);
        File.WriteAllText(path, "v1");
        var first = source.Pin();
        Assert.Equal(first, source.Pin());
        Assert.Single(Directory.GetFiles(archive));
        File.WriteAllText(Path.Combine(archive, first), "bad");
        Assert.Equal("v1", await source.ReadAsync(first, TestContext.Current.CancellationToken));
        File.WriteAllText(path, "v2");
        Assert.NotEqual(first, source.Pin());
        Assert.Equal("v1", await source.ReadAsync(first, TestContext.Current.CancellationToken));
        File.WriteAllText(Path.Combine(archive, first), "bad");
        await Assert.ThrowsAsync<InvalidDataException>(() => source.ReadAsync(first, TestContext.Current.CancellationToken));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.ReadAsync(first, new CancellationToken(true)));
        Assert.Equal(2, Directory.GetFiles(archive).Length);
    }

    [Theory]
    [InlineData("SOLUSDT")]
    [InlineData("BTCUSDT")]
    [InlineData("ETHUSDT")]
    public void HistoryCoverage(string symbol)
    {
        var store = new ResearchStore(root);
        var history = new History(store);
        var form = Conditions.Parse(Body, []);
        var run = store.Create("key", Body, form, () => "version").Run!;
        var start = form.Start.ToUnixTimeMilliseconds();
        var bar = new Minute(symbol, start, start + 60000, start + 61000, 1, 2, 1, 2, 0, "Bybit linear 1m");
        void Import(Minute item) => history.Import([JsonSerializer.Serialize(item)]);
        foreach (var other in run.Instruments().Where(s => s != symbol))
        {
            Import(bar with { Symbol = other });
        }

        Assert.Contains(symbol, history.Prepare(run, default).Reason);
        Import(bar);
        var ready = history.Prepare(run, default);
        Assert.NotNull(ready.Warning);
        Assert.NotNull(ready.DataVersion);
        store.Change(run, ready);
        foreach (var bad in new[] { bar with { Volume = null }, bar with { Low = 3 }, bar with { Closed = start },
            bar with { Available = long.MaxValue }, bar with { Source = "other" } })
        {
            Import(bad);
            Assert.Equal("Недостаточно данных", JsonSerializer.SerializeToElement(history.Prepare(run, default)).GetProperty("State").GetString());
            Assert.Equal(ready.DataVersion, store.Read()!.DataVersion);
        }
    }

    [Fact]
    public void DamagedCandleReleasesTheSlot()
    {
        var store = new ResearchStore(root);
        var form = Conditions.Parse(Body, []);
        var run = store.Create("one", Body, form, () => "test").Run!;
        using var db = store.Open();
        using var command = db.CreateCommand();
        command.CommandText = "INSERT INTO candles(symbol,opened,body) VALUES('SOLUSDT',$time,'{')";
        command.Parameters.AddWithValue("$time", form.Start.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
        var failed = store.Change(run, new History(store).Prepare(run, default))!;
        Assert.False(failed.Active);
        Assert.Null(failed.Session);
        Assert.Contains("SOLUSDT", failed.Reason);
        Assert.Contains("повреждена запись свечи", failed.Reason);
        Assert.Equal(202, store.Create("two", Body, form, () => "test").Status);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(root, true);
    }
}
