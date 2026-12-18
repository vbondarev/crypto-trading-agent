using System.Text.Json;
using System.Text.Json.Serialization;
using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Signals;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Indicators;
using Simulator.Core.Tests.Replay;

namespace Simulator.Core.Tests.Signals;

internal sealed record ExpectedSignalStage(long[] Events, SignalStageCoverage Coverage);
internal sealed record ExpectedSignalDiagnostic(long TimeMs, Dictionary<ReplaySignalStage, SignalStageSnapshot> Stages);
internal sealed record SignalScheduleExpectation(Dictionary<ReplaySignalStage, ExpectedSignalStage> Schedule,
    ExpectedSignalDiagnostic[] Diagnostics, GridExpectation Replay)
{
    internal static SignalScheduleExpectation Read(string path) =>
        TestFixtures.Read(Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetFileName(path))
            .Deserialize<SignalScheduleExpectation>(SignalScheduleFixture.Json)!;
}

internal sealed record SignalScheduleFixture(MoneyFixture Replay, HistoryBar[] Rows, Dictionary<int, HistoryBar[]> Warm,
    SignalStrategy Strategy, SignalScheduleMode? EntryOverride, long[] DiagnoseAt)
{
    internal static JsonSerializerOptions Json { get; } = new(ClosedSeriesFixture.Json)
    {
        Converters =
        {
            new JsonStringEnumConverter<ReplaySignalStage>(),
            new JsonStringEnumConverter<SignalScheduleMode>(),
            new JsonStringEnumConverter<SignalGroupClockMode>(),
            new JsonStringEnumConverter<SignalOperator>(),
        },
    };

    internal static SignalScheduleFixture Read(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var input = TestFixtures.Read(directory, Path.GetFileName(path));
        if (!input.TryGetProperty("sharedHistory", out var reference))
        {
            return Read(input);
        }

        if (reference.GetString() != "history.json")
        {
            throw new InvalidDataException("Unknown shared schedule history.");
        }

        return Read(input, TestFixtures.Read(directory, "history.json"));
    }

    internal static SignalScheduleFixture Read(JsonElement input, JsonElement? shared = null) =>
        new(MoneyFixture.Read(input.GetProperty("replay"), shared?.GetProperty("replay")),
            (shared ?? input).GetProperty("rows").Deserialize<HistoryBar[]>(Json)!,
            (shared ?? input).GetProperty("warm").Deserialize<Dictionary<int, HistoryBar[]>>(Json)!,
            input.GetProperty("strategy").Deserialize<SignalStrategy>(Json)!,
            input.GetProperty("entryOverride").Deserialize<SignalScheduleMode?>(Json),
            input.GetProperty("diagnoseAt").Deserialize<long[]>(Json)!);

    internal ClosedSeries Prepare() => new(Rows, Warm);

    internal ScheduledReplaySignals Schedule(ClosedSeries source) => StrategySignalScheduler.Build(source, Strategy,
        Replay.Options, Replay.Start, Replay.End, EntryOverride);

    internal ScheduledReplaySignals Schedule() => Schedule(Prepare());
}
