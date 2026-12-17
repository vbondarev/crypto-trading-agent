using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Simulator.Core.History;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.History;
using Xunit;

namespace Simulator.Core.Tests.Benchmarks;

public sealed class HistoryTimingTests
{
    public static bool Enabled => Environment.GetEnvironmentVariable("SIMULATOR_HISTORY_TIMING") == "1";

    [Fact(SkipUnless = nameof(Enabled), Skip = "Запускается по запросу через --simulator-benchmarks.")]
    public void Measure()
    {
        foreach (var assembly in new[] { typeof(HistoricalData).Assembly, GetType().Assembly })
        {
            Assert.Equal("Release", assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration);
        }

        var root = Environment.GetEnvironmentVariable("SIMULATOR_HISTORY_ARCHIVE")!;
        var path = Path.Combine(root, "full.json");
        LoadedHistory Full() => new HistoryFixture(path).Load();
        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        void Send(object result) => output.WriteLine("S01_RESULT=" + JsonSerializer.Serialize(result, S01Fixture.Json));

        HistoryFixture? fixture = null;
        Dictionary<string, byte[]>? files = null;
        LoadedHistory? loaded = null;
        while (input.ReadLine() is { } line)
        {
            var request = JsonSerializer.Deserialize<Request>(line, S01Fixture.Json)!;
            if (request.Phase == "cold")
            {
                loaded = Full();
                Send(new { runtime = Environment.Version.ToString(), count = loaded.Window.ExecutionTrade.Length });
                continue;
            }
            fixture ??= new HistoryFixture(path);
            files ??= fixture.Read();
            loaded ??= Full();
            if (request.Phase == "verify")
            {
                using var expected = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "full-expected.json")));
                var (data, instrument) = fixture.Parse(files);
                var split = new LoadedHistory(data, instrument, fixture.Slice(data));
                foreach (var result in new[] { loaded, split })
                {
                    HistoryComparison.Verify(expected.RootElement, HistoryComparison.Project(fixture, result));
                }

                Send(new { verified = true });
                continue;
            }
            Func<object> operation = request.Phase switch
            {
                "read" => fixture.Read,
                "parse" => () => fixture.Parse(files),
                "window" => () => fixture.Slice(loaded.Data),
                "full" => Full,
                _ => throw new InvalidDataException(request.Phase),
            };
            object? last = null;
            var start = Stopwatch.GetTimestamp();
            for (var i = 0; i < request.Iterations; i++)
            {
                last = operation();
            }

            var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            GC.KeepAlive(last);
            Send(new { elapsedMs });
        }
    }

    private sealed record Request(string Phase, int Iterations);
}
