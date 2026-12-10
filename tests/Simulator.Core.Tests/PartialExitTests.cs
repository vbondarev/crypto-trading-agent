using System.Text.Json;
using Simulator.Core;
using Xunit;

namespace Simulator.Core.Tests;

public sealed class PartialExitTests
{
    private static string Small(string file) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "S02.06", file);
    private static string? Archive => Environment.GetEnvironmentVariable("SIMULATOR_PARTIAL_ARCHIVE");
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
        Compare(fixture.Prepare(), fixture.Options, expected);
    }

    [Fact]
    public void PartialExitAllocatesEntryCostsAndFundingToTheRemainingQuantity()
    {
        var result = ReplayEngine.RunSeries(Case("open-ledger").Fixture.Prepare());
        Assert.Empty(result.Trades);
        var position = Assert.IsType<OpenPosition>(result.Position);
        var leg = Assert.Single(position.ExitLegs);
        Assert.Equal(.5, leg.Quantity, Tolerance);
        Assert.Equal(50, leg.Cost, Tolerance);
        Assert.Equal(.1, leg.EntryFee, Tolerance);
        Assert.Equal(.051, leg.ExitFee, Tolerance);
        Assert.Equal(0, leg.Funding, Tolerance);
        Assert.Equal(.849, result.Realized, Tolerance);
        Assert.Equal(.849, position.RealizedPartialNet, Tolerance);
        Assert.Equal(50, position.RemainingCost, Tolerance);
        Assert.Equal(.1, position.EntryFee, Tolerance);
        Assert.Equal(-.505, position.Funding, Tolerance);
        Assert.Equal(.251, result.Fees, Tolerance);
        Assert.Equal(.643, result.TotalNet, Tolerance);
        Assert.Equal(100, result.FinalBudget, Tolerance);
    }

    [Fact]
    public void ReinvestmentUsesProfitBeforeFundingOnceThePositionCloses()
    {
        var result = ReplayEngine.RunSeries(Case("reinvest-next-trade").Fixture.Prepare());
        var trade = Assert.Single(result.Trades);
        Assert.Equal(2, trade.ExitLegs.Count);
        Assert.Equal(1.6825, trade.Net, Tolerance);
        Assert.Equal(-.515, trade.ExitLegs[1].Funding, Tolerance);
        Assert.Equal(100, result.Minutes[1].Budget, Tolerance);
        Assert.Equal(102.1975, result.FinalBudget, Tolerance);
        Assert.Equal(1.02, result.Position!.Quantity, Tolerance);
    }

    [Theory]
    [InlineData("long-open-arm", "BREAK_EVEN", 102)]
    [InlineData("long-range-arm", "BREAK_EVEN", 101)]
    [InlineData("second-basis-take_profit", "BREAK_EVEN", 101)]
    [InlineData("second-basis-average", "BREAK_EVEN", 100)]
    [InlineData("short-resting-two", "TP", 98)]
    [InlineData("short-resting-three", "BREAK_EVEN", 100)]
    public void ProtectionAndRestingTakesFollowCandlePhases(string name, string reason, double price)
    {
        var trade = Assert.Single(ReplayEngine.RunSeries(Case(name).Fixture.Prepare()).Trades);
        Assert.Equal(reason, trade.Reason);
        Assert.Equal(price, trade.ExitPrice, Tolerance);
    }

    [Theory]
    [InlineData("zero-take", .1)]
    [InlineData("zero-take-zero-minimum", .1)]
    [InlineData("below-minimum-remainder", .3)]
    public void RejectedPartialDoesNotAdvanceTheLadderOrMovePositionMoney(string name, double quantity)
    {
        var result = ReplayEngine.RunSeries(Case(name).Fixture.Prepare());
        Assert.Equal(1, result.RejectedTakeLevels);
        Assert.Equal(0, result.PartialTakeFills);
        Assert.Equal(0, result.Realized);
        Assert.Empty(result.Position!.ExitLegs);
        Assert.Equal(quantity, result.Position.Quantity, Tolerance);
        Assert.Null(result.Position.BreakEvenPrice);
    }

    [Fact]
    public void PartialExitHasNoFixedTakeReentryException()
    {
        var result = ReplayEngine.RunSeries(Case("final-partial-no-reentry").Fixture.Prepare());
        Assert.Equal("TP", Assert.Single(result.Trades).Reason);
        Assert.Equal(1, result.SameBarReentriesBlocked);
        Assert.Equal("same_bar_reentry_blocked", result.Signals[^1].Reason);
        Assert.Null(result.Position);
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    public void BreakEvenCancelsTheQueuedOpeningAdd(bool armed, int fills)
    {
        var result = ReplayEngine.RunSeries(Case($"queued-signal-add-{armed}").Fixture.Prepare());
        Assert.Equal(fills, result.Position!.FilledOrders);
        Assert.Equal(armed, result.Position.AveragingCancelled);
        Assert.Equal(1, result.PartialTakeFills);
    }

    [Fact]
    public void FortyLegsKeepThePythonBudgetAtAbsoluteMoneyTolerance()
    {
        var result = ReplayEngine.RunSeries(Case("forty-closed-legs").Fixture.Prepare());
        Assert.Equal(40, Assert.Single(result.Trades).ExitLegs.Count);
        Assert.Equal(70188918.15570106, result.FinalBudget, Tolerance);
    }

    [Fact]
    public void FirstMismatchIdentifiesTheChangedLegBeforeADifferentFinalBudget()
    {
        var (fixture, expected) = Case("open-ledger");
        var index = Array.FindIndex(expected.Events, e => e.Leg is not null);
        var original = expected.Events[index];
        expected.Events[index] = original with { Leg = original.Leg! with { Net = 123 } };
        expected = expected with { Series = expected.Series with { FinalBudget = 456 } };
        var error = Assert.Throws<ReplayComparison.Mismatch>(() => Compare(fixture.Prepare(), fixture.Options, expected));
        Assert.Equal(original.TimeMs, error.Time);
        Assert.Contains("результат ноги", error.Message);
    }

    [Fact]
    public void PreparedTakeLevelsAreCopied()
    {
        var (fixture, expected) = Case("open-ledger");
        var prepared = fixture.Prepare();
        fixture.Options.PartialExit!.Takes[0] = new(.8, .25);
        Compare(prepared, fixture.Options, expected);
    }

    [Fact]
    public void InvalidPartialExitSettingsAreRejectedBeforeReplay()
    {
        var (fixture, _) = Case("open-ledger");
        var options = fixture.Options;
        var protection = new BreakEvenOptions("average", 0);
        ReplayOptions[] invalid =
        [
            options with { PartialExit = null },
            options with { Exit = "fixed" },
            options with { PartialExit = new([]) },
            options with { PartialExit = new(Enumerable.Range(1, 41).Select(i => new TakeProfitLevel(i / 100.0, 1.0 / 41)).ToArray()) },
            options with { PartialExit = new([new(.01, .5), new(.01, .5)]) },
            options with { PartialExit = new([new(.01, double.NaN), new(.02, .5)]) },
            options with { PartialExit = new([new(.01, .5), new(.02, .4)]) },
            options with { PartialExit = new([new(.01, 1)], protection) },
            options with { PartialExit = new([new(.01, .5), new(.02, .5)], protection with { Offset = 1 }) },
            options with { PartialExit = new([new(.01, .5), new(.02, .5)], protection with { Basis = "unknown" }) },
        ];
        foreach (var candidate in invalid)
            Assert.Throws<ArgumentException>(() => (fixture with { Options = candidate }).Prepare());
    }

    [Fact(SkipUnless = nameof(HasArchive), Skip = "NEEDS_DATA: SIMULATOR_PARTIAL_ARCHIVE")]
    public void HistoricalPartialExitsMatchPython()
    {
        string PathFor(string name) => Path.Combine(Archive!, name);
        string[] labels = ["grid-LONG", "grid-SHORT", "be-open-LONG", "be-open-SHORT", "be-close-LONG", "be-close-SHORT"];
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
            var result = Compare(input, fixture.Options, expected);
            Assert.Equal(3942, result.Minutes.Count);
            Assert.Equal(new FundingCoverage("COMPLETE", 9, 9, 0, 0), slice.Coverage);
        }
    }

    private static SeriesResult Compare(PreparedReplay prepared, ReplayOptions options, GridExpectation expected)
    {
        var events = new List<GridEvent>();
        var result = ReplayEngine.RunSeries(prepared, events.Add);
        GridComparison.Verify(expected, result, events, prepared.Instrument, options, withSignalActions: true);
        return result;
    }

    private static (MoneyFixture Fixture, GridExpectation Expected) Case(string label)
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
