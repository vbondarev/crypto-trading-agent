using System.Text.Json;
using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;
using Simulator.Core.Signals;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.History;
using Simulator.Core.Tests.Replay;
using Xunit;

namespace Simulator.Core.Tests.Signals;

public sealed class SignalScheduleTests
{
    private static string Small(string file) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "S02.09", file);
    private static string? Archive => Environment.GetEnvironmentVariable("SIMULATOR_SCHEDULE_ARCHIVE");
    public static bool HasArchive => !string.IsNullOrWhiteSpace(Archive);

    public static TheoryData<string> Cases() =>
        TestFixtures.Names(Path.GetDirectoryName(Small("small.json"))!);

    [Fact]
    public void SyntheticInputsMatchManifest() => VerifyManifest(Small, ["small.json"]);

    [Theory]
    [MemberData(nameof(Cases))]
    public void SyntheticSignalsAndExecutionMatchReference(string name)
    {
        var (fixture, expected) = Case(name);
        Compare(fixture, expected, fixture.Schedule());
    }

    [Theory]
    [InlineData("market-open-boundary", true, true)]
    [InlineData("limit-open-boundary", false, true)]
    [InlineData("candle-open-boundary", false, true)]
    [InlineData("last-close-no-next-open", false, false)]
    [InlineData("clock-does-not-close-at-end", false, false)]
    public void OpeningAndClosingChecksDependOnExecutionAndClock(string name, bool checkStart, bool eventAtEnd)
    {
        var (fixture, _) = Case(name);
        var signals = fixture.Schedule();
        var events = signals.Stages[ReplaySignalStage.Entry].Events;
        Assert.Equal(checkStart, events.Contains(fixture.Replay.Start));
        Assert.Equal(eventAtEnd, events.Contains(fixture.Replay.End));
        Assert.Throws<ArgumentOutOfRangeException>(() => signals.Describe(fixture.Replay.Start));
        Assert.Throws<ArgumentOutOfRangeException>(() => signals.Describe(fixture.Replay.End + 1));
    }

    [Fact]
    public void SlowCrossFiresOnceEvenOnFasterGroupCloses()
    {
        var (fixture, expected) = Case("faster-clock-keeps-one-slow-cross");
        var schedule = fixture.Schedule();
        Assert.Equal(fixture.Replay.Start + 6 * PreparedReplay.MinuteMs,
            Assert.Single(schedule.Stages[ReplaySignalStage.Entry].Events));
        Compare(fixture, expected, schedule);
    }

    [Fact]
    public void LastSignalCannotExecuteAtTheNextOpenOutsideTheWindow()
    {
        var (fixture, expected) = Case("last-boundary-entry-deferred");
        var replay = fixture.Replay;
        var prefix = fixture.Rows[0].Prices;
        foreach (var excludedPrice in new[] { 70d, 170d })
        {
            var next = new Candle(replay.End, excludedPrice, excludedPrice, excludedPrice, excludedPrice);
            var history = new HistoricalData(
                fixture.Rows.Append(new HistoryBar(next)),
                replay.Mark.Prepend(prefix).Append(next), replay.Funding, null, replay.Instrument, fixture.Warm);
            var dataset = new ReplayDataset(history, replay.Start, replay.End);
            var actual = dataset.Run(new("last-close", replay.Start, replay.End, replay.Options, fixture.Strategy, fixture.EntryOverride));
            Assert.Contains(replay.End, actual.Schedule.Stages[ReplaySignalStage.Entry].Events);
            Assert.Null(actual.Replay.Position);
            Assert.Equal("next_open_outside_window", actual.Replay.Signals[^1].Reason);
            SignalScheduleComparison.Verify(fixture, expected, actual.Schedule);
            GridComparison.VerifyResult(expected.Replay.Series, actual.Replay, replay.Instrument, replay.Options,
                withSignalActions: true);
        }
    }

    [Fact]
    public void ShiftAndNonfiniteConstantKeepThreeValuedCoverage()
    {
        var (fixture, _) = Case("three-valued-groups");
        var original = fixture.Strategy.Entry.Groups[0][0];
        var nan = new SignalOperand(new(ClosedValueKind.Constant) { Constant = double.NaN });
        var filter = original with { Left = original.Left with { Spec = new(ClosedValueKind.Candle, 1) }, Right = nan };
        var strategy = fixture.Strategy with
        {
            Entry = new([[filter], [filter, fixture.Strategy.Entry.Groups[0][1]]]),
        };
        var result = StrategySignalScheduler.Build(fixture.Prepare(), strategy, fixture.Replay.Options,
            fixture.Replay.Start, fixture.Replay.End);
        var entry = result.Stages[ReplaySignalStage.Entry];
        Assert.Equal("INCOMPLETE", entry.Coverage.Status);
        Assert.Equal(entry.Coverage.Groups[0].Checked, entry.Coverage.Groups[0].Undefined);
        Assert.Equal(0, entry.Coverage.Groups[1].Undefined);
        Assert.Empty(entry.Events);
        var diagnostic = result.Describe(fixture.Replay.End)[ReplaySignalStage.Entry];
        Assert.Null(diagnostic.Groups[0].Filters[0].Right.Value);
        Assert.Null(diagnostic.Groups[0].Matched);
        Assert.False(diagnostic.Groups[1].Matched);

        var badShift = filter with { Left = filter.Left with { Shift = -1 } };
        Assert.Throws<ArgumentOutOfRangeException>(() => StrategySignalScheduler.Build(fixture.Prepare(),
            strategy with { Entry = new([[badShift]]) }, fixture.Replay.Options, fixture.Replay.Start, fixture.Replay.End));
    }

    [Fact]
    public void InvalidStageAndClockConfigurationsAreRejectedBeforeExecution()
    {
        var (fixture, _) = Case("per-group-legacy-override");
        var grouped = fixture.Strategy;
        var source = fixture.Prepare();
        var options = fixture.Replay.Options;
        ScheduledReplaySignals Schedule(SignalStrategy strategy, ReplayOptions execution, SignalScheduleMode? mode = null) =>
            StrategySignalScheduler.Build(source, strategy, execution, fixture.Replay.Start, fixture.Replay.End, mode);

        Assert.Throws<ArgumentException>(() => Schedule(grouped with { Entry = grouped.Entry with { Clocks = [] } }, options));
        Assert.Throws<ArgumentException>(() => Schedule(grouped with
        {
            Entry = grouped.Entry with { Clocks = [new(SignalGroupClockMode.FixedCloses, [0])] },
        }, options, SignalScheduleMode.UnionCloses));
        Assert.Throws<ArgumentException>(() => Schedule(grouped with
        {
            Entry = grouped.Entry with { Clocks = [new(SignalGroupClockMode.FixedCloses, [2, 2])] },
        }, options));
        Assert.Throws<ArgumentException>(() => Schedule(grouped with
        {
            Entry = grouped.Entry with { Clocks = [new(SignalGroupClockMode.ArgumentCloses, [])] },
        }, options));
        Assert.Throws<ArgumentException>(() => Schedule(grouped with { Exit = null }, options));
        Assert.Throws<ArgumentException>(() => Schedule(grouped with { Exit = new([[]]) }, options));
        Assert.Throws<ArgumentException>(() => Schedule(grouped, options with { Exit = "partial" }));
        Assert.Throws<ArgumentException>(() => Schedule(grouped, options with { Grid = null }));
        Assert.Throws<ArgumentException>(() => Schedule(grouped, options with { SignalStop = new(null) }));

        var (union, _) = Case("mixed-cross-and-shift");
        Assert.Throws<ArgumentException>(() => Schedule(union.Strategy, options, SignalScheduleMode.PerGroup));
        Assert.Throws<ArgumentException>(() => Schedule(union.Strategy, options, SignalScheduleMode.LegacyTriggerOnly));
        Assert.Throws<ArgumentException>(() => Schedule(union.Strategy with
        {
            Entry = union.Strategy.Entry with { Clocks = [new(SignalGroupClockMode.ArgumentCloses)] },
        }, options));
    }

    [Fact]
    public void PreparedSignalsAreIndependentOfLaterInputChanges()
    {
        var (fixture, expected) = Case("separate-clocks");
        var prepared = fixture.Schedule();
        Array.Clear(fixture.Strategy.Entry.Groups[0]);
        Array.Clear(fixture.Strategy.Entry.Clocks!);
        Array.Clear(fixture.Replay.Options.Grid!.Weights);
        Compare(fixture, expected, prepared);
    }

    [Theory]
    [InlineData("legacy-exit-drives-add-without-separate-groups", 2, false)]
    [InlineData("fixed-exit-drives-legacy-add", 2, false)]
    [InlineData("explicit-add-groups-override-legacy-fallback", 1, true)]
    public void LegacyAddReusesExitOnlyWithoutAnExplicitAddStage(string name, int filled, bool addStage)
    {
        var (fixture, expected) = Case(name);
        var actual = fixture.Schedule();
        Compare(fixture, expected, actual);
        Assert.Equal(addStage, actual.Stages.ContainsKey(ReplaySignalStage.Add));
        var input = fixture.Replay;
        var result = ReplayEngine.RunSeries(actual.PrepareReplay(input.Trade, input.Mark, input.Instrument, input.Funding));
        Assert.Equal(filled, result.Position!.FilledOrders);
    }

    [Fact]
    public void FirstMismatchReportsTheEarlierSignalAcrossActions()
    {
        var (fixture, expected) = Case("separate-clocks");
        var actual = fixture.Schedule();
        var entry = expected.Schedule[ReplaySignalStage.Entry];
        expected.Schedule[ReplaySignalStage.Entry] = entry with { Events = [.. entry.Events, fixture.Replay.End + 1] };
        var add = expected.Schedule[ReplaySignalStage.Add];
        expected.Schedule[ReplaySignalStage.Add] = add with { Events = [fixture.Replay.Start, .. add.Events] };
        var error = Assert.Throws<ReplayComparison.Mismatch>(() =>
            SignalScheduleComparison.VerifyEvents(fixture.Replay.End, expected.Schedule, actual.Stages));
        Assert.Equal(fixture.Replay.Start, error.Time);
        Assert.Contains("Add", error.Message);
    }

    [Fact(SkipUnless = nameof(HasArchive), Skip = "NEEDS_DATA: SIMULATOR_SCHEDULE_ARCHIVE")]
    [Trait("Profile", "Archive")]
    public void HistoricalSignalsAndExecutionsMatchReference()
    {
        string PathFor(string name) => Path.Combine(Archive!, name);
        string[] labels = ["union", "per-group", "legacy"];
        VerifyManifest(PathFor, labels.SelectMany(x => new[] { x + ".json", x + "-expected.json" }).ToArray());
        var root = Environment.GetEnvironmentVariable("SIMULATOR_HISTORY_ARCHIVE")
            ?? throw new InvalidDataException("NEEDS_DATA: SIMULATOR_HISTORY_ARCHIVE");
        var history = new HistoryFixture(Path.Combine(root, "full.json")).Load();
        foreach (var name in labels)
        {
            var fixture = SignalScheduleFixture.Read(PathFor(name + ".json"));
            var expected = SignalScheduleExpectation.Read(PathFor(name + "-expected.json"));
            var window = history.Data.Window(fixture.Replay.Start, fixture.Replay.End);
            Assert.Equal(window.Trade, fixture.Rows);
            Assert.Equal(window.ExecutionTrade, fixture.Replay.Trade);
            Assert.Equal(window.ExecutionMark, fixture.Replay.Mark);
            Assert.Equal(fixture.Replay.Instrument with { PriceScale = 3 }, history.Data.Instrument);
            Assert.Equal(history.Data.Funding.OrderBy(pair => pair.Key), fixture.Replay.Funding.OrderBy(pair => pair.Key));
            Assert.Equal(history.Data.Warm.Keys.Order(), fixture.Warm.Keys.Order());
            foreach (var (interval, warm) in history.Data.Warm)
            {
                Assert.Equal(warm, fixture.Warm[interval]);
            }

            var actual = fixture.Schedule();
            Compare(fixture, expected, actual);
        }
    }

    private static void Compare(SignalScheduleFixture fixture, SignalScheduleExpectation expected, ScheduledReplaySignals actual)
    {
        SignalScheduleComparison.Verify(fixture, expected, actual);
        var replay = fixture.Replay;
        var prepared = actual.PrepareReplay(replay.Trade, replay.Mark, replay.Instrument, replay.Funding);
        var events = new List<GridEvent>();
        var result = ReplayEngine.RunSeries(prepared, events.Add);
        GridComparison.Verify(expected.Replay, result, events, replay.Instrument, replay.Options, withSignalActions: true);
    }

    private static (SignalScheduleFixture Fixture, SignalScheduleExpectation Expected) Case(string label)
    {
        var row = TestFixtures.Case(Path.GetDirectoryName(Small("small.json"))!, label);
        return (SignalScheduleFixture.Read(row.GetProperty("input")),
            row.GetProperty("expected").Deserialize<SignalScheduleExpectation>(SignalScheduleFixture.Json)!);
    }

    private static void VerifyManifest(Func<string, string> path, string[] names)
    {
        S01Fixture.VerifyHashes(path, names);
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path("manifest.json")));
        Assert.Equal("0025a5d81e891234b09cf956e1665345ade254c2", doc.RootElement.GetProperty("referenceCommit").GetString());
    }
}
