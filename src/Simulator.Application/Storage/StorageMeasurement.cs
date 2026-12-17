using Simulator.Application.Studies;
using System.Diagnostics;
using System.Text.Json;

namespace Simulator.Application.Storage;

internal static class StorageMeasurement
{
    // Run in a disposable container. Never write benchmark rows into the application volume.
    public static async Task MeasureAsync()
    {
        var store = new ResearchStore(Directory.CreateTempSubdirectory().FullName);
        var conditions = new Conditions("SOLUSDT", "LONG", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddMinutes(1),
            50, 500, 5, 50, 10, 10, 20);
        var run = store.Create("sample", JsonSerializer.SerializeToElement(conditions), conditions, () => "sample").Run!;
        var history = new History(store);
        var line = JsonSerializer.Serialize(new Minute("SOLUSDT", 0, 60000, 60001, 1, 2, 1, 2, 0, ResearchContract.Source));
        using var started = new ManualResetEventSlim();
        using var finished = new CancellationTokenSource();
        var loading = Task.Run(() =>
        {
            do
            {
                history.Import(Enumerable.Repeat(line, 250));
                started.Set();
            }
            while (!finished.IsCancellationRequested);
        });
        var samples = new List<double>();
        try
        {
            if (!started.Wait(TimeSpan.FromSeconds(10)))
            {
                throw new TimeoutException();
            }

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
            finished.Cancel();
            await loading;
        }

        samples.Sort();
        Console.WriteLine(JsonSerializer.Serialize(new { samples = samples.Count, p50Ms = samples[24], p95Ms = samples[47], maxMs = samples[^1] }));
    }
}
