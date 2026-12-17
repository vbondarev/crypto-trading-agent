using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Simulator.Core.Indicators;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Indicators;
using Xunit;

namespace Simulator.Core.Tests.Benchmarks;

public sealed class ResearchTimingTests
{
    public static bool Enabled => Environment.GetEnvironmentVariable("SIMULATOR_RESEARCH_TIMING") == "1";

    [Fact(SkipUnless = nameof(Enabled), Skip = "Запускается по запросу через --simulator-benchmarks.")]
    public void Measure()
    {
        foreach (var assembly in new[] { typeof(ClosedSeries).Assembly, GetType().Assembly })
        {
            Assert.Equal("Release", assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration);
        }

        var directory = Environment.GetEnvironmentVariable("SIMULATOR_RESEARCH_ARCHIVE")!;
        var scenario = Environment.GetEnvironmentVariable("SIMULATOR_RESEARCH_SCENARIO")!;
        var path = Path.Combine(directory, scenario + ".json");
        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        void Send(object result) => output.WriteLine("S01_RESULT=" + JsonSerializer.Serialize(result, S01Fixture.Json));
        ResearchFixture? fixture = null;
        ClosedSeries? cached = null;
        while (input.ReadLine() is { } line)
        {
            var request = JsonSerializer.Deserialize<Request>(line, S01Fixture.Json)!;
            fixture ??= ResearchFixture.Read(path);
            cached ??= fixture.Prepare();
            if (request.Phase == "cold")
            {
                Send(new
                {
                    runtime = Environment.Version.ToString(),
                    result = fixture.Schedule(cached).ToDictionary(pair => pair.Key, pair => new
                    {
                        events = pair.Value.Events.Count,
                        undefined = pair.Value.Coverage.Groups[0].Undefined,
                    }),
                });
                continue;
            }

            if (request.Phase == "verify")
            {
                fixture.Verify(cached);
                Send(new { verified = true });
                continue;
            }

            Func<object> operation = request.Phase switch
            {
                "prepare" => fixture.Prepare,
                "replay" => () => fixture.Schedule(cached),
                "full" => () => fixture.Schedule(fixture.Prepare()),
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
