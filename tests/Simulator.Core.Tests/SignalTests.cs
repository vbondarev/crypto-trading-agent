using System.Text.Json;
using Simulator.Core;
using Xunit;

namespace Simulator.Core.Tests;

public sealed class SignalTests
{
    private static string Small(string file) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "S02.05", file);
    private static string? Archive => Environment.GetEnvironmentVariable("SIMULATOR_SIGNAL_ARCHIVE");
    public static bool HasArchive => !string.IsNullOrWhiteSpace(Archive);
    private const double Tolerance = S01Fixture.MoneyTolerance;

    public static TheoryData<string> Cases()
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Small("small.json")));
        var names = new TheoryData<string>();
        foreach (var row in doc.RootElement.EnumerateArray())
            names.Add(row.GetProperty("name").GetString()!);
        return names;
    }

    [Fact]
    public void SyntheticInputsMatchManifest() => VerifyManifest(Small, ["small.json"]);

    [Theory]
    [MemberData(nameof(Cases))]
    public void SyntheticCasesMatchPython(string name)
    {
        var (fixture, expected) = Case(name);
        var events = new List<GridEvent>();
        var result = ReplayEngine.RunSeries(fixture.Prepare(), events.Add);
        GridComparison.Verify(expected, result, events, fixture.Instrument, fixture.Options, withSignalActions: true);
    }

    [Fact]
    public void ARejectedAddLeavesTheSameAllocationForTheNextSignal()
    {
        var (fixture, _) = Case("retry-add");
        var result = ReplayEngine.Run(fixture.Prepare());
        var failed = Assert.Single(result.RejectedAdds);
        Assert.Equal(1, failed.Order);
        Assert.False(failed.QuantityBelowMinimum);
        Assert.True(failed.NotionalBelowMinimum);
        Assert.Equal(4.98, failed.Notional, Tolerance);
        Assert.Equal(.12, result.Position!.Quantity, Tolerance);
        Assert.Equal(2, result.Position.FilledOrders);
        Assert.Equal(.01046, result.Fees, Tolerance);
    }

    [Fact]
    public void RejectedNextOpenAddKeepsTheNextMark()
    {
        var (fixture, _) = Case("rejected-next-open-mark");
        var result = ReplayEngine.RunSeries(fixture.Prepare());
        Assert.True(Assert.Single(result.RejectedAdds).QuantityBelowMinimum);
        Assert.Equal(1, result.Position!.FilledOrders);
        Assert.Equal(200, result.Minutes[2].MarkPrice, Tolerance);
        Assert.Equal(50, result.Minutes[2].Equity, Tolerance);
    }

    [Theory]
    [InlineData("LONG", -1.09)]
    [InlineData("SHORT", 1.09)]
    public void NextOpenExitUsesNewMarkForFundingAndPreviousCloseForTheCurve(string side, double payment)
    {
        var (fixture, _) = Case($"exit-next-open-{side}");
        var result = ReplayEngine.RunSeries(fixture.Prepare());
        var trade = Assert.Single(result.Trades);
        Assert.Equal("SIGNAL_STOP", trade.Reason);
        Assert.Equal(payment, trade.Funding, Tolerance);
        Assert.Equal(payment, result.Funding, Tolerance);
        Assert.Equal(101, result.Minutes[1].MarkPrice, Tolerance);
    }

    [Theory]
    [InlineData("entry", "entry")]
    [InlineData("add", "signal_add")]
    [InlineData("take", "signal_take_profit")]
    [InlineData("stop", "signal_stop")]
    [InlineData("stop-beats-signal", "signal_stop")]
    public void LastMinuteRecordsOneDeferredAction(string name, string action)
    {
        var (fixture, _) = Case("end-" + name);
        var result = ReplayEngine.RunSeries(fixture.Prepare());
        Assert.Equal(new DeferredAction(fixture.End, action), Assert.Single(result.DeferredActions));
        Assert.Empty(result.Trades);
    }

    [Fact]
    public void FixedTakeCanExecuteWhenSignalStopIsDeferredAtTheCutoff()
    {
        var (fixture, _) = Case("end-fixed-beats-stop");
        var result = ReplayEngine.RunSeries(fixture.Prepare());
        Assert.Empty(result.DeferredActions);
        Assert.Equal("TP", Assert.Single(result.Trades).Reason);
    }

    [Theory]
    [InlineData("LONG", 95)]
    [InlineData("SHORT", 105)]
    public void OrdinaryStopExecutesOnExactTouch(string side, double stop)
    {
        var (fixture, _) = Case($"ordinary-exact-touch-{side}");
        var result = ReplayEngine.RunSeries(fixture.Prepare());
        Assert.NotEqual(0, result.Minutes[1].Quantity);
        var trade = Assert.Single(result.Trades);
        Assert.Equal(fixture.End, trade.ExitMs);
        Assert.Equal("STOP", trade.Reason);
        Assert.Equal(stop, trade.ExitPrice, Tolerance);
    }

    [Theory]
    [InlineData("signal-stop-LONG-0.02", "SIGNAL_STOP", 0)]
    [InlineData("signal-stop-SHORT-0.02", "SIGNAL_STOP", 0)]
    [InlineData("signal-stop-LONG--0.02", "SIGNAL_STOP", 0)]
    [InlineData("signal-stop-SHORT--0.02", "SIGNAL_STOP", 0)]
    [InlineData("take-gate-LONG-0.02", "SIGNAL", 1)]
    [InlineData("take-gate-SHORT-0.02", "SIGNAL", 1)]
    public void ExactPriceThresholdTriggersOnTheSecondSignal(string name, string reason, int blocked)
    {
        var (fixture, _) = Case(name);
        var result = ReplayEngine.RunSeries(fixture.Prepare());
        var trade = Assert.Single(result.Trades);
        Assert.Equal(fixture.End, trade.ExitMs);
        Assert.Equal(fixture.Trade[^1].Close, trade.ExitPrice, Tolerance);
        Assert.Equal(reason, trade.Reason);
        Assert.Equal(blocked, result.BlockedTakeSignals);
    }

    [Theory]
    [InlineData("cancel-and-reenter-False-False", 0, 1, "same_bar_reentry_blocked")]
    [InlineData("cancel-and-reenter-False-True", 0, 1, "limit_entry_submitted")]
    [InlineData("cancel-and-reenter-True-False", 1, 0, "limit_entry_submitted")]
    [InlineData("cancel-and-reenter-True-True", 1, 0, "limit_entry_submitted")]
    public void PendingCancellationIsCountedOnceAndRespectsReentry(string name, int pullUps, int signalExits, string outcome)
    {
        var (fixture, _) = Case(name);
        var result = ReplayEngine.RunSeries(fixture.Prepare());
        Assert.Equal(pullUps, result.PullUpCancellations);
        Assert.Equal(signalExits, result.SignalExitCancellations.Count);
        Assert.Equal(outcome, result.Signals[^1].Reason);
        Assert.Equal(outcome == "limit_entry_submitted", result.Pending is not null);
        Assert.Equal(0, result.Fees);
    }

    [Fact]
    public void PreparedActionStreamsAreCopied()
    {
        var (fixture, expected) = Case("retry-add");
        var input = fixture.Prepare();
        Array.Clear(fixture.Actions!.Adds);
        var events = new List<GridEvent>();
        var result = ReplayEngine.RunSeries(input, events.Add);
        GridComparison.Verify(expected, result, events, fixture.Instrument, fixture.Options, withSignalActions: true);
    }

    [Fact(SkipUnless = nameof(HasArchive), Skip = "NEEDS_DATA: SIMULATOR_SIGNAL_ARCHIVE")]
    public void HistoricalActionsMatchPython()
    {
        string PathFor(string name) => Path.Combine(Archive!, name);
        string[] labels = ["fixed-LONG", "fixed-SHORT", "next-LONG", "next-SHORT", "close-LONG", "close-SHORT"];
        VerifyManifest(PathFor, labels.SelectMany(x => new[] { x + ".json", x + "-expected.json" }).ToArray());
        var root = Environment.GetEnvironmentVariable("SIMULATOR_HISTORY_ARCHIVE")
            ?? throw new InvalidDataException("NEEDS_DATA: SIMULATOR_HISTORY_ARCHIVE");
        var source = new HistoryFixture(Path.Combine(root, "full.json")).Load();
        var rule = source.Data.Instrument with
        {
            PriceScale = source.Instrument.TryGetProperty("priceScale", out var scale) ? int.Parse(scale.ToString(),
                System.Globalization.CultureInfo.InvariantCulture) : null,
        };
        foreach (var label in labels)
        {
            var fixture = MoneyFixture.Read(PathFor(label + ".json"));
            var expected = GridExpectation.Read(PathFor(label + "-expected.json"));
            var slice = source.Data.Window(fixture.Start, fixture.End);
            Assert.Equal(fixture.Trade, slice.ExecutionTrade);
            Assert.Equal(fixture.Mark, slice.ExecutionMark);
            Assert.Equal(fixture.Instrument, rule);
            Assert.Equal(fixture.Funding.OrderBy(x => x.Key), source.Data.Funding.OrderBy(x => x.Key));
            var input = new PreparedReplay(slice.ExecutionTrade, slice.ExecutionMark, fixture.Start, fixture.End,
                fixture.Signals, rule, fixture.Options, source.Data.Funding, fixture.Actions);
            var events = new List<GridEvent>();
            var result = ReplayEngine.RunSeries(input, events.Add);
            GridComparison.Verify(expected, result, events, rule, fixture.Options, withSignalActions: true);
            Assert.Equal(3942, result.Minutes.Count);
            Assert.Equal(new FundingCoverage("COMPLETE", 9, 9, 0, 0), slice.Coverage);
        }
    }

    private static (MoneyFixture, GridExpectation) Case(string label)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Small("small.json")));
        var row = doc.RootElement.EnumerateArray().Single(row => row.GetProperty("name").GetString() == label);
        return (MoneyFixture.Read(row.GetProperty("input")),
            row.GetProperty("expected").Deserialize<GridExpectation>(S01Fixture.Json)!);
    }

    private static void VerifyManifest(Func<string, string> path, string[] names)
    {
        S01Fixture.VerifyHashes(path, names);
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path("manifest.json")));
        Assert.Equal("0025a5d81e891234b09cf956e1665345ade254c2", doc.RootElement.GetProperty("pythonCommit").GetString());
    }
}
