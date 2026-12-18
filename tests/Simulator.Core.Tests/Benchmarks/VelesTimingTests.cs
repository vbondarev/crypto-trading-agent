using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Veles;
using Simulator.Core.Veles;
using Xunit;

namespace Simulator.Core.Tests.Benchmarks;

public sealed class VelesTimingTests
{
    public static bool Enabled => Environment.GetEnvironmentVariable("SIMULATOR_VELES_TIMING") == "1";

    [Fact(SkipUnless = nameof(Enabled), Skip = "Запускается по запросу через --simulator-benchmarks.")]
    public void Measure()
    {
        foreach (var assembly in new[] { typeof(VelesComparison).Assembly, GetType().Assembly })
        {
            Assert.Equal("Release", assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration);
        }

        var directory = Environment.GetEnvironmentVariable("SIMULATOR_VELES_ARCHIVE")!;
        var scenario = Environment.GetEnvironmentVariable("SIMULATOR_VELES_SCENARIO")!;
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "manifest.json")));
        var files = manifest.RootElement.GetProperty("windows").GetProperty(scenario).GetProperty("files");
        var path = Path.Combine(directory, scenario);
        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        void Send(object result) => output.WriteLine("S01_RESULT=" + JsonSerializer.Serialize(result, S01Fixture.Json));
        VelesFixture Prepare() => VelesFixture.ReadHistorical(path, files);
        VelesFixture? cached = null;
        VelesComparisonResult? compared = null;
        while (input.ReadLine() is { } line)
        {
            var request = JsonSerializer.Deserialize<Request>(line, S01Fixture.Json)!;
            cached ??= Prepare();
            compared ??= cached.Compare();
            if (request.Phase == "cold")
            {
                var computed = (Dictionary<string, object?>)compared!.Fields["deals"]!;
                Send(new
                {
                    runtime = Environment.Version.ToString(),
                    result = new
                    {
                        paired = computed["matching_entries"],
                        matchingExitTimes = computed["matching_exit_times"],
                        balanced = computed["platform_rows"],
                        local = computed["local_rows"],
                    },
                });
                continue;
            }

            if (request.Phase == "verify")
            {
                using var expected = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(path, "expected.json")));
                VelesFixture.Verify(expected.RootElement, compared, scenario);
                Send(new { verified = true });
                continue;
            }

            Func<object?> operation = request.Phase switch
            {
                "prepare" => Prepare,
                "replay" => cached.Compare,
                "full" => () => Prepare().Compare(),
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
