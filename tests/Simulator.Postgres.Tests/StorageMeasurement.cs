using System.Diagnostics;
using System.Text.Json;
using Simulator.Contracts.Studies;
using Xunit;
using Simulator.Application.Storage.CandleHistory;
using Simulator.Application.Storage.Repositories;

namespace Simulator.Postgres.Tests;

public sealed class StorageMeasurement : TestDatabase
{
    // Запускать в одноразовом контейнере. Данные замера нельзя записывать в рабочий том приложения.
    [Fact]
    public async Task MeasureAsync()
    {
        var store = new ResearchStore(Connection);
        var conditions = new Conditions("SOLUSDT", "LONG", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddMinutes(1),
            50, 500, 5, 50, 10, 10, 20);
        var run = (await store.Create("sample", JsonSerializer.SerializeToElement(conditions), conditions, _ => Task.FromResult("sample"), token: TestContext.Current.CancellationToken)).Run!;
        var history = new History(store);
        var line = JsonSerializer.Serialize(new Minute("SOLUSDT", 0, 60000, 60001, 1, 2, 1, 2, 0, ResearchContract.Source));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var finished = new CancellationTokenSource();
        var loading = LoadAsync();
        async Task LoadAsync()
        {
            do
            {
                await history.ImportAsync(Enumerable.Repeat(line, 250).ToArray(), finished.Token);
                started.TrySetResult();
            }
            while (!finished.IsCancellationRequested);
        }

        var samples = new List<double>();
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

            for (var i = 1; i <= 50; i++)
            {
                var start = Stopwatch.GetTimestamp();
                run = (await store.Change(run, run with { Sequence = i }, token: TestContext.Current.CancellationToken)) ?? throw new InvalidOperationException();
                samples.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                await Task.Delay(5, TestContext.Current.CancellationToken);
            }
        }
        finally
        {
            await finished.CancelAsync();
            try
            {
                await loading;
            }
            catch (OperationCanceledException) when (finished.IsCancellationRequested)
            {
                // Штатное завершение фоновой загрузки.
            }
        }

        Assert.Equal(50, samples.Count);
        samples.Sort();
        await Console.Out.WriteLineAsync(JsonSerializer.Serialize(new { samples = samples.Count, p50Ms = samples[24], p95Ms = samples[47], maxMs = samples[^1] }).AsMemory(), TestContext.Current.CancellationToken);
    }
}
