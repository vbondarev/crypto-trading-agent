using System.Text.Json;
using System.Text.Json.Serialization;
using Simulator.Core;

namespace Simulator.Core.Tests;

internal sealed record ExpectedSignalStage(long[] Events, SignalStageCoverage Coverage);
internal sealed record ExpectedSignalDiagnostic(long TimeMs, Dictionary<ReplaySignalStage, SignalStageSnapshot> Stages);
internal sealed record SignalScheduleExpectation(Dictionary<ReplaySignalStage, ExpectedSignalStage> Schedule,
    ExpectedSignalDiagnostic[] Diagnostics, GridExpectation Replay)
{
    internal static SignalScheduleExpectation Read(string path) =>
        JsonSerializer.Deserialize<SignalScheduleExpectation>(File.ReadAllBytes(path), SignalScheduleFixture.Json)!;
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
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        return Read(document.RootElement);
    }

    internal static SignalScheduleFixture Read(JsonElement input) =>
        new(MoneyFixture.Read(input.GetProperty("replay")),
            input.GetProperty("rows").Deserialize<HistoryBar[]>(Json)!,
            input.GetProperty("warm").Deserialize<Dictionary<int, HistoryBar[]>>(Json)!,
            input.GetProperty("strategy").Deserialize<SignalStrategy>(Json)!,
            input.GetProperty("entryOverride").Deserialize<SignalScheduleMode?>(Json),
            input.GetProperty("diagnoseAt").Deserialize<long[]>(Json)!);

    internal ClosedSeries Prepare() => new(Rows, Warm);

    internal ScheduledReplaySignals Schedule(ClosedSeries source) => StrategySignalScheduler.Build(source, Strategy,
        Replay.Options, Replay.Start, Replay.End, EntryOverride);

    internal ScheduledReplaySignals Schedule() => Schedule(Prepare());
}
