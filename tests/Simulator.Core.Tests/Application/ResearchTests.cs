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
            "Восстановление", "Завершено", "Ошибка", "Отменено", "Проверка пройдена" },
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
