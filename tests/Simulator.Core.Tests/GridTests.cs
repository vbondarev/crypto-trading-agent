using System.Text.Json;
using Simulator.Core;
using Xunit;

namespace Simulator.Core.Tests;

public sealed class GridTests
{
    private static string Small(string file) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "S02.04", file);
    private static string? Archive => Environment.GetEnvironmentVariable("SIMULATOR_GRID_ARCHIVE");
    public static bool HasArchive => !string.IsNullOrWhiteSpace(Archive);
    private const double Tolerance = S01Fixture.MoneyTolerance;

    public static TheoryData<string> Cases()
    {
        using var file = JsonDocument.Parse(File.ReadAllBytes(Small("small.json")));
        var names = new TheoryData<string>();
        foreach (var row in file.RootElement.EnumerateArray())
            names.Add(row.GetProperty("name").GetString()!);
        return names;
    }

    [Fact]
    public void SmallInputsMatchManifest() => VerifyManifest(Small, ["small.json"]);

    [Theory]
    [MemberData(nameof(Cases))]
    public void SyntheticCasesMatchPython(string name)
    {
        var (fixture, expected) = Case(name);
        var input = fixture.Prepare();
        var events = new List<GridEvent>();
        var actual = ReplayEngine.RunSeries(input, events.Add);
        GridComparison.Verify(expected, actual, events, fixture.Instrument, fixture.Options);
        Assert.Equal(actual.TotalNet, ReplayEngine.RunSeries(input).TotalNet);
    }

    [Theory]
    [InlineData("scale-3-11.740", 1)]
    [InlineData("scale-3-11.741", 1)]
    [InlineData("scale-3-11.742", 0)]
    public void PriceScaleIsIndependentOfTick(string name, int cancellations)
    {
        var (fixture, _) = Case(name);
        var result = ReplayEngine.Run(fixture.Prepare());
        Assert.Equal(cancellations, result.PullUpCancellations);
        if (cancellations == 0)
            Assert.Equal(11.741, result.Pending!.PullUpPrice!.Value, Tolerance);
        else
            Assert.Null(result.Pending);
    }

    [Fact]
    public void LimitSlotsRefillForTheNextMinuteAndFundingUsesTheEarlierQuantity()
    {
        var (fixture, _) = Case("slots-LONG-SIMPLE-2-False");
        var events = new List<GridEvent>();
        var result = ReplayEngine.RunSeries(fixture.Prepare(), events.Add);
        Assert.Equal([0, 2, 4, 4], result.Minutes.Select(row => row.FilledOrders));
        var charge = Assert.Single(events, e => e.Kind == "funding");
        var fills = events.Where(e => e.Kind == "fill").ToArray();
        Assert.Equal(fills[0].Quantity!.Value + fills[1].Quantity!.Value, charge.Quantity!.Value, Tolerance);
        Assert.Equal(fills[0].TimeMs, charge.TimeMs);
        Assert.Equal(charge.TimeMs, fills[2].BarStartMs);
        Assert.Equal(-charge.Quantity.Value * 103 * .001, charge.FundingPayment!.Value, Tolerance);
    }

    [Fact]
    public void PreparedGridCopiesTheInputArrays()
    {
        var (fixture, expected) = Case("slots-LONG-SIMPLE-2-False");
        var prepared = fixture.Prepare();
        fixture.Options.Grid!.Offsets[1] = 100;
        fixture.Options.Grid.Weights[0] = 100;
        var events = new List<GridEvent>();
        var result = ReplayEngine.RunSeries(prepared, events.Add);
        GridComparison.Verify(expected, result, events, fixture.Instrument, fixture.Options);
    }

    [Fact]
    public void IgnoredSingleStartSignalReturnsAnEmptyResult()
    {
        var (fixture, _) = Case("only-start-LONG-True-True");
        var single = ReplayEngine.Run(fixture.Prepare());
        Assert.Null(single.Trade);
        Assert.Null(single.Position);
        Assert.Null(single.Pending);
        Assert.False(single.EntryRejected);
        Assert.False(single.EntryDeferred);
        Assert.Empty(ReplayEngine.RunSeries(fixture.Prepare()).Signals);
    }

    [Fact]
    public void RejectedGridLeavesNoPendingOrderOrFee()
    {
        var (fixture, _) = Case("reject-one-order");
        var actual = ReplayEngine.Run(fixture.Prepare());
        Assert.True(actual.EntryRejected);
        Assert.Equal(1, Assert.Single(actual.RejectedOrders).Order);
        Assert.Null(actual.Pending);
        Assert.Null(actual.Position);
        Assert.Equal(0, actual.Fees);
    }

    [Fact]
    public void ZeroSizedAddAtZeroMinimumDoesNotRejectTheGrid()
    {
        var (fixture, _) = Case("zero-sized-add");
        var events = new List<GridEvent>();
        var result = ReplayEngine.RunSeries(fixture.Prepare(), events.Add);
        Assert.Empty(result.RejectedOrders);
        Assert.Equal(2, result.Position!.FilledOrders);
        var add = Assert.Single(events, e => e.Decision == "add");
        Assert.Equal(0d, add.Quantity);
        Assert.Equal(.198, result.Fees, Tolerance);
    }

    [Fact]
    public void DiagnosticSelectsAnEarlierMinuteOverALaterFill()
    {
        var (fixture, expected) = Case("slots-LONG-SIMPLE-2-False");
        var events = new List<GridEvent>();
        var result = ReplayEngine.RunSeries(fixture.Prepare(), events.Add);
        var last = events.FindLastIndex(e => e.Kind == "fill");
        events[last] = events[last] with { Fee = 999 };
        var minutes = result.Minutes.ToArray();
        minutes[0] = minutes[0] with { ActiveOrders = 5, Budget = 777 };
        var error = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => GridComparison.Verify(expected,
            result with { Minutes = minutes }, events, fixture.Instrument, fixture.Options));
        Assert.Contains("2026-01-01T23:59:00", error.Message);
        Assert.Contains("бюджет", error.Message);
        Assert.DoesNotContain("999", error.Message);
        minutes[0] = minutes[0] with { Budget = result.Minutes[0].Budget };
        error = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => GridComparison.Verify(expected,
            result with { Minutes = minutes }, events, fixture.Instrument, fixture.Options));
        Assert.Contains("активных уровней", error.Message);
        Assert.DoesNotContain("999", error.Message);
    }

    [Fact]
    public void DiagnosticNamesTheFirstDifference()
    {
        var (fixture, expected) = Case("reject-one-order");
        var events = new List<GridEvent>();
        var result = ReplayEngine.RunSeries(fixture.Prepare(), events.Add);
        events[0] = events[0] with { Reference = 123 };
        var error = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => GridComparison.Verify(expected, result, events, fixture.Instrument, fixture.Options));
        Assert.Contains("событие 1", error.Message);
        Assert.Contains("опорная цена | Python: 100 | C#: 123", error.Message);
    }

    [Fact(SkipUnless = nameof(HasArchive), Skip = "NEEDS_DATA: SIMULATOR_GRID_ARCHIVE")]
    public void HistoryMatchesPython()
    {
        var labels = new List<string>();
        foreach (var side in new[] { "LONG", "SHORT" })
            labels.AddRange([$"full-custom-{side}", $"full-simple-{side}", $"candle-simple-{side}",
                $"ambiguity-{side}-fill", $"ambiguity-{side}-pull_up"]);
        string PathFor(string name) => Path.Combine(Archive!, name);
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
                fixture.Signals, rule, fixture.Options, source.Data.Funding);
            var events = new List<GridEvent>();
            var result = ReplayEngine.RunSeries(input, events.Add);
            GridComparison.Verify(expected, result, events, rule, fixture.Options);
            if (label.StartsWith("ambiguity-", StringComparison.Ordinal))
            {
                Assert.Equal(3, result.Minutes.Count);
                Assert.Equal(1, result.AmbiguousLimitEntries);
                Assert.Equal(label.EndsWith("-fill", StringComparison.Ordinal), result.Position is not null);
            }
            else
            {
                Assert.Equal(3942, result.Minutes.Count);
                Assert.Equal(67, result.Signals.Count);
                Assert.Equal(4, result.Position!.FilledOrders);
                Assert.Equal(new FundingCoverage("COMPLETE", 9, 9, 0, 0), slice.Coverage);
            }
        }
    }

    private static (MoneyFixture, GridExpectation) Case(string name)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Small("small.json")));
        var row = doc.RootElement.EnumerateArray().Single(x => x.GetProperty("name").GetString() == name);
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
