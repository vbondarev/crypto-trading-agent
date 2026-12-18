using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Replay;
using Xunit;

namespace Simulator.Core.Tests.Benchmarks;

public sealed class ReplayStatisticsTimingTests
{
    public static bool Enabled => Environment.GetEnvironmentVariable("SIMULATOR_STATISTICS_TIMING") == "1";

    [Fact(SkipUnless = nameof(Enabled), Skip = "Запускается по запросу через --simulator-benchmarks.")]
    public void Measure()
    {
        foreach (var assembly in new[] { typeof(ReplayEngine).Assembly, GetType().Assembly })
        {
            Assert.Equal("Release", assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration);
        }

        var directory = Environment.GetEnvironmentVariable("SIMULATOR_STATISTICS_ARCHIVE")!;
        var scenario = Environment.GetEnvironmentVariable("SIMULATOR_STATISTICS_SCENARIO")!;
        var path = Path.Combine(directory, scenario + ".json");
        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        void Send(object result) => output.WriteLine("S01_RESULT=" + JsonSerializer.Serialize(result, S01Fixture.Json));
        StatisticsFixture? fixture = null;
        ClosedSeries? warmed = null;
        ReplayArtifactRun? cached = null;
        while (input.ReadLine() is { } line)
        {
            var request = JsonSerializer.Deserialize<Request>(line, S01Fixture.Json)!;
            fixture ??= StatisticsFixture.Read(path);
            warmed ??= fixture.Prepare();
            cached ??= fixture.Run(warmed);
            IReadOnlyDictionary<string, byte[]> Serialize(ReplayArtifactRun run) => ReplayArtifactWriter.Encode(fixture.Evidence, [run]);
            if (request.Phase == "cold")
            {
                _ = Serialize(cached);
                var result = cached.Report;
                Send(new
                {
                    runtime = Environment.Version.ToString(),
                    result = new
                    {
                        minutes = result.Replay.Minutes.Count,
                        closed = result.Replay.Trades.Count,
                        stopExits = result.Statistics.StopExits,
                        equityDrawdown = result.Statistics.EquityDrawdown,
                        economicNet = result.Statistics.EconomicNet,
                    },
                });
                continue;
            }

            if (request.Phase == "verify")
            {
                fixture.Verify();
                Send(new { verified = true });
                continue;
            }

            Func<object> operation = request.Phase switch
            {
                "prepare" => () => fixture.Run(warmed),
                "replay" => () => Serialize(cached),
                "full" => () => Serialize(fixture.Run(warmed)),
                _ => throw new InvalidDataException(request.Phase),
            };
            object? last = null;
            var start = Stopwatch.GetTimestamp();
            for (var i = 0; i < request.Iterations; i++)
            {
                last = operation();
            }

            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            GC.KeepAlive(last);
            Send(new { elapsedMs = elapsed });
        }
    }

    private sealed record Request(string Phase, int Iterations);
}
