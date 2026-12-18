using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Simulator.Core.Indicators;
using Simulator.Core.Signals;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Signals;
using Xunit;

namespace Simulator.Core.Tests.Benchmarks;

public sealed class SignalScheduleTimingTests
{
    public static bool Enabled => Environment.GetEnvironmentVariable("SIMULATOR_SCHEDULE_TIMING") == "1";

    [Fact(SkipUnless = nameof(Enabled), Skip = "Запускается по запросу через --simulator-benchmarks.")]
    public void Measure()
    {
        foreach (var assembly in new[] { typeof(StrategySignalScheduler).Assembly, GetType().Assembly })
        {
            Assert.Equal("Release", assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration);
        }

        var root = Environment.GetEnvironmentVariable("SIMULATOR_SCHEDULE_ARCHIVE")!;
        var scenario = Environment.GetEnvironmentVariable("SIMULATOR_SCHEDULE_SCENARIO")!;
        var path = Path.Combine(root, scenario + ".json");
        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        void Send(object result) => output.WriteLine("S01_RESULT=" + JsonSerializer.Serialize(result, S01Fixture.Json));
        SignalScheduleFixture? fixture = null;
        ClosedSeries? prepared = null;
        ScheduledReplaySignals? cold = null;
        while (input.ReadLine() is { } line)
        {
            var request = JsonSerializer.Deserialize<Request>(line, S01Fixture.Json)!;
            if (request.Phase == "cold")
            {
                fixture = SignalScheduleFixture.Read(path);
                prepared = fixture.Prepare();
                cold = fixture.Schedule(prepared);
                Send(new
                {
                    runtime = Environment.Version.ToString(),
                    result = cold.Stages.ToDictionary(pair => pair.Key.ToString(), pair => new
                    {
                        events = pair.Value.Events.Count,
                        checkedCount = pair.Value.Coverage.Groups.Sum(group => group.Checked),
                        undefined = pair.Value.Coverage.Groups.Sum(group => group.Undefined),
                    }),
                });
                continue;
            }

            fixture ??= SignalScheduleFixture.Read(path);
            prepared ??= fixture.Prepare();
            ScheduledReplaySignals Schedule() => fixture.Schedule(prepared);
            ScheduledReplaySignals Full() => fixture.Schedule(fixture.Prepare());
            if (request.Phase == "verify")
            {
                var expected = SignalScheduleExpectation.Read(Path.Combine(root, scenario + "-expected.json"));
                SignalScheduleComparison.VerifyEvents(fixture.Replay.End, expected.Schedule, (cold ?? Full()).Stages);
                SignalScheduleComparison.VerifyEvents(fixture.Replay.End, expected.Schedule, Schedule().Stages);
                Send(new { verified = true });
                continue;
            }

            Func<object> operation = request.Phase switch
            {
                "prepare" => fixture.Prepare,
                "replay" => Schedule,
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
