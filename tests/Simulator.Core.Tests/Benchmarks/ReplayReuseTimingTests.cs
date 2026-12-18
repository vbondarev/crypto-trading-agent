using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Simulator.Core.History;
using Simulator.Core.Replay;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Replay;
using Simulator.Core.Tests.Signals;
using Xunit;

namespace Simulator.Core.Tests.Benchmarks;

public sealed class ReplayReuseTimingTests
{
    public static bool Enabled => Environment.GetEnvironmentVariable("SIMULATOR_REUSE_TIMING") == "1";

    [Fact(SkipUnless = nameof(Enabled), Skip = "Запускается по запросу через --simulator-benchmarks.")]
    public void Measure()
    {
        foreach (var assembly in new[] { typeof(ReplayDataset).Assembly, GetType().Assembly })
        {
            Assert.Equal("Release", assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration);
        }

        var scenario = Environment.GetEnvironmentVariable("SIMULATOR_REUSE_SCENARIO");
        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        void Send(object result) => output.WriteLine("S01_RESULT=" + JsonSerializer.Serialize(result, S01Fixture.Json));
        if (scenario == "disk")
        {
            MeasureDisk(input, Send);
            return;
        }

        var cases = (scenario == "union" ? ReplayReuseTests.Labels[..1] : ReplayReuseTests.Labels)
            .Select(label => (Label: label,
                Fixture: SignalScheduleFixture.Read(Path.Combine(ReplayReuseTests.ScheduleArchive, label + ".json"))))
            .ToArray();
        var first = cases[0].Fixture;
        var prefix = first.Rows.Take(first.Rows.Length - first.Replay.Mark.Length).Select(row => row.Prices);
        foreach (var item in cases)
        {
            Assert.Equal(first.Rows, item.Fixture.Rows);
            Assert.Equal(first.Replay.Mark, item.Fixture.Replay.Mark);
            Assert.Equal(first.Replay.Instrument, item.Fixture.Replay.Instrument);
            Assert.Equal(first.Replay.Funding.OrderBy(rate => rate.Key), item.Fixture.Replay.Funding.OrderBy(rate => rate.Key));
            Assert.Equal(first.Warm.Keys, item.Fixture.Warm.Keys);
            foreach (var (interval, rows) in first.Warm)
            {
                Assert.Equal(rows, item.Fixture.Warm[interval]);
            }
        }
        var history = new HistoricalData(first.Rows, prefix.Concat(first.Replay.Mark), first.Replay.Funding,
            480, first.Replay.Instrument, first.Warm);
        var jobs = cases.Select(item => ReplayReuseTests.Request(item.Label, item.Fixture)).ToArray();
        ReplayDataset Prepare() => new(history, first.Replay.Start, first.Replay.End);
        var prepared = Prepare();
        var cold = prepared.RunBatch(jobs);
        while (input.ReadLine() is { } line)
        {
            var request = JsonSerializer.Deserialize<Request>(line, S01Fixture.Json)!;
            switch (request.Phase)
            {
                case "cold":
                    Send(new { runtime = Environment.Version.ToString(), result = cold.Select(Project).ToArray() });
                    break;
                case "verify":
                    var warm = prepared.RunBatch(jobs);
                    for (var i = 0; i < cases.Length; i++)
                    {
                        var expected = SignalScheduleExpectation.Read(Path.Combine(ReplayReuseTests.ScheduleArchive,
                            cases[i].Label + "-expected.json"));
                        ReplayReuseTests.Verify(prepared, cases[i].Fixture, expected, cold[i]);
                        ReplayReuseTests.Verify(prepared, cases[i].Fixture, expected, warm[i]);
                    }
                    Send(new { verified = true });
                    break;
                case "cache":
                    var observed = Prepare();
                    observed.RunBatch(jobs);
                    var firstBatch = observed.SignalCache;
                    observed.RunBatch(jobs);
                    Send(new { firstBatch, afterRepeat = observed.SignalCache });
                    break;
                default:
                    Func<object> operation = request.Phase switch
                    {
                        "prepare" => Prepare,
                        "replay" => () => prepared.RunBatch(jobs),
                        "full" => () => Prepare().RunBatch(jobs),
                        _ => throw new InvalidDataException(request.Phase),
                    };
                    Send(new { elapsedMs = Time(operation, request.Iterations) });
                    break;
            }
        }
    }

    private static void MeasureDisk(StreamReader input, Action<object> send)
    {
        var path = Path.Combine(ReplayReuseTests.HistoryArchive, "full.json");
        var cache = Environment.GetEnvironmentVariable("SIMULATOR_REUSE_CACHE")!;
        LoadedReplayHistory Read() => new HistoricalReplayManifest(path).Load();
        LoadedReplayHistory Hit() => new HistoricalReplayManifest(path).LoadCached(cache);
        var baseline = Read();
        Assert.Equal(14, new HistoricalReplayManifest(path).Sources.Count);
        while (input.ReadLine() is { } line)
        {
            var request = JsonSerializer.Deserialize<Request>(line, S01Fixture.Json)!;
            switch (request.Phase)
            {
                case "cold":
                    send(new { runtime = Environment.Version.ToString(), result = new
                    {
                        count = baseline.Window.ExecutionTrade.Length,
                        funding = baseline.Data.Funding.Count,
                    } });
                    break;
                case "verify":
                    Hit();
                    var hit = Hit();
                    Assert.True(hit.CandleCacheHit);
                    Assert.Equal(baseline.Window.Trade, hit.Window.Trade);
                    Assert.Equal(baseline.Window.Mark, hit.Window.Mark);
                    Assert.Equal(baseline.Window.Coverage, hit.Window.Coverage);
                    Assert.Equal(baseline.Data.Funding, hit.Data.Funding);
                    Assert.Equal(baseline.Data.Instrument, hit.Data.Instrument);
                    send(new { verified = true });
                    break;
                default:
                    Func<object> operation = request.Phase switch
                    {
                        "read" => Read,
                        "hit" => Hit,
                        _ => throw new InvalidDataException(request.Phase),
                    };
                    send(new { elapsedMs = Time(operation, request.Iterations) });
                    break;
            }
        }
    }

    private static object Project(ReplayBatchResult row) => new
    {
        count = row.Replay.Minutes.Count,
        closed = row.Replay.Trades.Count,
        row.Replay.TotalNet,
        row.Replay.Funding,
        row.Replay.FinalBudget,
        stages = row.Schedule.Stages.ToDictionary(pair => pair.Key.ToString(), pair => pair.Value.Events),
    };

    private static double Time(Func<object> operation, int iterations)
    {
        object? last = null;
        var timer = Stopwatch.GetTimestamp();
        for (var i = 0; i < iterations; i++)
        {
            last = operation();
        }

        var elapsed = Stopwatch.GetElapsedTime(timer).TotalMilliseconds;
        GC.KeepAlive(last);
        return elapsed;
    }

    private sealed record Request(string Phase, int Iterations);
}
