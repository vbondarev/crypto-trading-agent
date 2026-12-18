using System.Diagnostics;
using System.Text.Json;
using Simulator.Application.Studies;

namespace Simulator.Application.Storage;

internal static class StorageMeasurement
{
    // Запускать в одноразовом контейнере. Данные замера нельзя записывать в рабочий том приложения.
    public static async Task MeasureAsync()
    {
        var store = new ResearchStore(Directory.CreateTempSubdirectory().FullName);
        var conditions = new Conditions("SOLUSDT", "LONG", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddMinutes(1),
            50, 500, 5, 50, 10, 10, 20);
        var run = store.Create("sample", JsonSerializer.SerializeToElement(conditions), conditions, () => "sample").Run!;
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
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

            for (var i = 1; i <= 50; i++)
            {
                var start = Stopwatch.GetTimestamp();
                run = store.Change(run, run with { Sequence = i }) ?? throw new InvalidOperationException();
                samples.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                await Task.Delay(5);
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

        samples.Sort();
        await Console.Out.WriteLineAsync(JsonSerializer.Serialize(new { samples = samples.Count, p50Ms = samples[24], p95Ms = samples[47], maxMs = samples[^1] }));
    }
}
