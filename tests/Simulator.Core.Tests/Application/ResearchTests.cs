using System.Text.Json;
using Simulator.Application.Studies;
using Simulator.Contracts.Studies;
using Xunit;
using Simulator.Application.Storage.CandleHistory;
using Simulator.Application.Storage.ResearchInstructions;

namespace Simulator.Core.Tests.Application;

using History = Simulator.Application.Storage.CandleHistory.History;

public sealed class ResearchTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory().FullName;
    private static readonly JsonElement Body = JsonSerializer.Deserialize<JsonElement>("""
        {"symbol":"SOLUSDT","side":"LONG","start":"2024-01-01T00:00+03:00","end":"2024-01-01T00:01+03:00",
         "margin":"Cross","deposit":50,"capital":500,"leverage":5,"reinvest":50,"gain":10,"loss":10,"sensitivity":20}
        """);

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
    public void ContractStates()
    {
        Assert.Equal(new[] { "Подготовка данных", "Недостаточно данных", "Запуск координатора", "Анализ",
            "Восстановление", "Завершено", "Ошибка", "Отменено", "Проверка пройдена", "Рынок завершён" },
            JsonSerializer.Deserialize<string[]>(JsonSerializer.Serialize(Enum.GetValues<ResearchStatus>())));
        Assert.Equal(new[] { "stopping", "stopped", "running", "login", "lost", "done", "limit", "retry", "modelUnavailable", "failed" },
            JsonSerializer.Deserialize<string[]>(JsonSerializer.Serialize(Enum.GetValues<CoordinatorStatus>())));
    }

    [Fact]
    public void RecoveryAndStopKeepCheckpoint()
    {
        var run = new Research("job", Conditions.Parse(Body, []), "hash", 1)
        {
            Session = "session", Generation = 3, ContextRead = true, DataVersion = "snapshot",
        };
        var unavailable = ResearchTransitions.Transition(run, new(CoordinatorStatus.ModelUnavailable));
        Assert.Equal(ResearchStatus.Error, unavailable.State);
        Assert.False(unavailable.Active);
        Assert.Equal(run.Generation, unavailable.Generation);
        Assert.Contains("модель", unavailable.Reason);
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
        await File.WriteAllTextAsync(path, "v1", TestContext.Current.CancellationToken);
        var first = await source.Pin(TestContext.Current.CancellationToken);
        Assert.Equal(first, await source.Pin(TestContext.Current.CancellationToken));
        Assert.Single(Directory.GetFiles(archive));
        await File.WriteAllTextAsync(Path.Combine(archive, first), "bad", TestContext.Current.CancellationToken);
        Assert.Equal("v1", await source.ReadAsync(first, TestContext.Current.CancellationToken));
        await File.WriteAllTextAsync(path, "v2", TestContext.Current.CancellationToken);
        Assert.NotEqual(first, await source.Pin(TestContext.Current.CancellationToken));
        Assert.Equal("v1", await source.ReadAsync(first, TestContext.Current.CancellationToken));
        await File.WriteAllTextAsync(Path.Combine(archive, first), "bad", TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidDataException>(() => source.ReadAsync(first, TestContext.Current.CancellationToken));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.ReadAsync(first, new CancellationToken(true)));
        Assert.Equal(2, Directory.GetFiles(archive).Length);
    }

    public void Dispose()
    {
        Directory.Delete(root, true);
    }
}
