using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Simulator.Core.Replay;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Replay;
using Xunit;

namespace Simulator.Core.Tests.Benchmarks;

public sealed class GridTimingTests
{
    public static bool Enabled => Environment.GetEnvironmentVariable("SIMULATOR_GRID_TIMING") == "1";

    [Fact(SkipUnless = nameof(Enabled), Skip = "Запускается по запросу через --simulator-benchmarks.")]
    public void Measure()
    {
        foreach (var assembly in new[] { typeof(ReplayEngine).Assembly, GetType().Assembly })
        {
            Assert.Equal("Release", assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration);
        }

        var root = Environment.GetEnvironmentVariable("SIMULATOR_GRID_ARCHIVE")!;
        var scenario = Environment.GetEnvironmentVariable("SIMULATOR_GRID_SCENARIO")!;
        var path = Path.Combine(root, scenario + ".json");
        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        void Send(object result) => output.WriteLine("S01_RESULT=" + JsonSerializer.Serialize(result, S01Fixture.Json));
        MoneyFixture? source = null;
        PreparedReplay? prepared = null;
        SeriesResult? cold = null;
        while (input.ReadLine() is { } line)
        {
            var request = JsonSerializer.Deserialize<Request>(line, S01Fixture.Json)!;
            if (request.Phase == "cold")
            {
                source = MoneyFixture.Read(path);
                prepared = source.Prepare();
                cold = ReplayEngine.RunSeries(prepared);
                Send(new
                {
                    runtime = Environment.Version.ToString(),
                    result = new
                    {
                        count = cold.Minutes.Count, closed = cold.Trades.Count, cold.TotalNet, cold.Funding,
                        cold.FinalBudget, cold.Fees, cold.Missed, cancellations = cold.PullUpCancellations,
                        ambiguous = cold.AmbiguousLimitEntries,
                    },
                });
                continue;
            }

            source ??= MoneyFixture.Read(path);
            PreparedReplay Prepare() => source.Prepare();
            prepared ??= Prepare();
            SeriesResult Full() => ReplayEngine.RunSeries(Prepare());

            if (request.Phase == "verify")
            {
                var reference = GridExpectation.Read(Path.Combine(root, $"{scenario}-expected.json"));
                foreach (var actual in new[] { cold ?? Full(), ReplayEngine.RunSeries(prepared) })
                {
                    GridComparison.VerifyResult(reference.Series, actual, source.Instrument, source.Options, withSignalActions: source.Actions is not null);
                }

                if (source.TickMinutes is { Length: > 0 })
                {
                    var events = new List<GridEvent>();
                    var diagnostic = ReplayEngine.RunSeries(prepared, events.Add);
                    GridComparison.Verify(reference, diagnostic, events, source.Instrument, source.Options,
                        withSignalActions: true);
                }
                Send(new { verified = true });
                continue;
            }

            Func<object> operation = request.Phase switch
            {
                "prepare" => Prepare,
                "replay" => () => ReplayEngine.RunSeries(prepared),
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
