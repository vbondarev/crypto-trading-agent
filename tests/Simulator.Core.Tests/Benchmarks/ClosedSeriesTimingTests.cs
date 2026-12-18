using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Simulator.Core.Indicators;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Indicators;
using Xunit;

namespace Simulator.Core.Tests.Benchmarks;

public sealed class ClosedSeriesTimingTests
{
    public static bool Enabled => Environment.GetEnvironmentVariable("SIMULATOR_SERIES_TIMING") == "1";

    [Fact(SkipUnless = nameof(Enabled), Skip = "Запускается по запросу через --simulator-benchmarks.")]
    public void Measure()
    {
        foreach (var assembly in new[] { typeof(ClosedSeries).Assembly, GetType().Assembly })
        {
            Assert.Equal("Release", assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration);
        }

        var root = Environment.GetEnvironmentVariable("SIMULATOR_SERIES_ARCHIVE")!;
        var scenario = Environment.GetEnvironmentVariable("SIMULATOR_SERIES_SCENARIO")!;
        var path = Path.Combine(root, scenario + ".json");
        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        void Send(object result) => output.WriteLine("S01_RESULT=" + JsonSerializer.Serialize(result, S01Fixture.Json));
        ClosedSeriesFixture? source = null;
        ClosedSeriesFixture? prepared = null;
        SeriesSnapshot? cold = null;
        while (input.ReadLine() is { } line)
        {
            var request = JsonSerializer.Deserialize<Request>(line, S01Fixture.Json)!;
            if (request.Phase == "cold")
            {
                source = ClosedSeriesFixture.Read(path);
                prepared = source.Prepare();
                cold = prepared.Evaluate();
                Send(new { runtime = Environment.Version.ToString(), result = cold.Summary() });
                continue;
            }

            source ??= ClosedSeriesFixture.Read(path);
            prepared ??= source.Prepare();
            SeriesSnapshot Full() => source.Prepare().Evaluate();
            if (request.Phase == "verify")
            {
                var expected = SeriesSnapshot.Read(Path.Combine(root, scenario + "-expected.json"));
                ClosedSeriesComparison.Verify(source, expected, cold ?? Full());
                ClosedSeriesComparison.Verify(source, expected, prepared.Evaluate());
                Send(new { verified = true });
                continue;
            }

            Func<object> operation = request.Phase switch
            {
                "prepare" => source.Prepare,
                "replay" => prepared.Evaluate,
                "full" => Full,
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
