using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Simulator.Core.Exits;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Replay;
using Xunit;

namespace Simulator.Core.Tests.Benchmarks;

public sealed class ExitResearchTimingTests
{
    public static bool Enabled => Environment.GetEnvironmentVariable("SIMULATOR_EXIT_RESEARCH_TIMING") == "1";

    [Fact(SkipUnless = nameof(Enabled), Skip = "Запускается по запросу через --simulator-benchmarks.")]
    public void Measure()
    {
        foreach (var assembly in new[] { typeof(ExitResearch).Assembly, GetType().Assembly })
        {
            Assert.Equal("Release", assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration);
        }

        var directory = Environment.GetEnvironmentVariable("SIMULATOR_EXIT_RESEARCH_ARCHIVE")!;
        var scenario = Environment.GetEnvironmentVariable("SIMULATOR_EXIT_RESEARCH_SCENARIO")!;
        var path = Path.Combine(directory, scenario + ".json");
        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        void Send(object result) => output.WriteLine("S01_RESULT=" + JsonSerializer.Serialize(result, S01Fixture.Json));
        ExitResearchFixture? fixture = null;
        ExitFilterPreparation? cached = null;
        ExitMatrixResult? current = null;
        while (input.ReadLine() is { } line)
        {
            var request = JsonSerializer.Deserialize<Request>(line, S01Fixture.Json)!;
            fixture ??= ExitResearchFixture.Read(path);
            ExitFilterPreparation Prepare() => ExitResearch.PrepareFilters(fixture.Data, fixture.Plan!, reuseSignals: false);
            cached ??= Prepare();
            current ??= ExitResearch.RunMatrix(cached);
            if (request.Phase == "cold")
            {
                var pair = Assert.Single(current.Pairs);
                Send(new
                {
                    runtime = Environment.Version.ToString(),
                    result = new
                    {
                        training = pair.Windows["train"].Count,
                        selected = pair.SelectedOnTraining,
                        status = pair.Validation.Status,
                        trades = current.Trades.Count,
                    },
                });
                continue;
            }

            if (request.Phase == "verify")
            {
                using var expected = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, scenario + "-expected.json")));
                fixture.Verify(expected.RootElement, current);
                Send(new { verified = true });
                continue;
            }

            Func<object> operation = request.Phase switch
            {
                "prepare" => Prepare,
                "replay" => () => ExitResearch.RunMatrix(cached),
                "full" => () => ExitResearch.RunMatrix(Prepare()),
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
