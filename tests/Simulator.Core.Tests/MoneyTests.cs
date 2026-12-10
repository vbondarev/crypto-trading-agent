using System.Text.Json;
using Simulator.Core;
using Xunit;

namespace Simulator.Core.Tests;

public sealed class MoneyTests
{
    private static string Small(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "S02.03", name);
    private static string? Archive => Environment.GetEnvironmentVariable("SIMULATOR_MONEY_ARCHIVE");
    public static bool HasArchive => !string.IsNullOrWhiteSpace(Archive);
    private const double Tolerance = S01Fixture.MoneyTolerance;

    public static TheoryData<string> Cases()
    {
        using var file = JsonDocument.Parse(File.ReadAllBytes(Small("small.json")));
        var cases = new TheoryData<string>();
        foreach (var row in file.RootElement.EnumerateArray())
            cases.Add(row.GetProperty("name").GetString()!);
        return cases;
    }

    [Fact]
    public void SmallInputsMatchManifest() => VerifyManifest(Small, ["small.json"]);

    [Theory]
    [MemberData(nameof(Cases))]
    public void SmallCasesMatchPython(string name)
    {
        var (fixture, expected) = SmallCase(name);
        var actual = ReplayEngine.RunSeries(fixture.Prepare());
        ReplayComparison.Verify(expected, actual, fixture.Instrument, withFundingAndBudget: true);
        Assert.Equal(actual.Realized + (actual.Position?.Net ?? 0), actual.TotalNet, Tolerance);
        Assert.Equal(actual.Trades.Sum(t => t.EntryFee + t.ExitFee) + (actual.Position?.EntryFee ?? 0),
            actual.Fees, Tolerance);
        Assert.Equal(actual.Trades.Sum(t => t.Funding) + (actual.Position?.Funding ?? 0), actual.Funding, Tolerance);
    }

    [Theory]
    [InlineData("ledger", 7.40, 51.69, 1.03)]
    [InlineData("fundingTurnsProfitIntoLoss", -2.05, 51.69, 1.03)]
    [InlineData("fundingMasksCostLoss", .545, 50.0, 1.0)]
    [InlineData("noReinvest", 7.40, 50.0, 1.0)]
    [InlineData("fullReinvest", 7.40, 58.45, 1.16)]
    [InlineData("reentry", 7.40, 51.69, 1.03)]
    public void ManualLedger(string name, double net, double budget, double quantity)
    {
        var (fixture, _) = SmallCase(name);
        var actual = ReplayEngine.RunSeries(fixture.Prepare());
        var trade = Assert.Single(actual.Trades);
        Assert.Equal(net, trade.Net, Tolerance);
        Assert.Equal(budget, actual.FinalBudget, Tolerance);
        Assert.Equal(quantity, actual.Position!.Quantity, Tolerance);
        if (name is "ledger" or "reentry")
        {
            Assert.Equal(10, trade.PricePnl, Tolerance);
            Assert.Equal(-1.05, trade.Funding, Tolerance);
            Assert.Equal(1.55, trade.EntryFee + trade.ExitFee, Tolerance);
        }
        if (name == "ledger")
        {
            Assert.Equal(-5.1191, actual.Position.Net, Tolerance);
            Assert.Equal(2.2809, actual.TotalNet, Tolerance);
        }
        if (name == "reentry")
        {
            Assert.Equal(trade.ExitMs, actual.Position.EntryMs);
            Assert.Equal(98, actual.Minutes[1].MarkPrice);
            Assert.Equal(0, actual.Position.Funding);
        }
    }

    [Theory]
    [InlineData("LONG", 100.345, 102.35, .99)]
    [InlineData("SHORT", 99.655, 97.66, 1)]
    public void MarketEntryRemainsOffTickAndOnlyTheExactTakeCloses(string side, double entry, double target, double quantity)
    {
        var (fixture, _) = SmallCase($"slippage-{side}");
        var actual = ReplayEngine.RunSeries(fixture.Prepare());
        var trade = Assert.Single(actual.Trades);
        Assert.Equal(entry, trade.EntryPrice, Tolerance);
        Assert.Equal(target, trade.ExitPrice, Tolerance);
        Assert.Equal(quantity, trade.Quantity, Tolerance);
        Assert.Equal(fixture.End, trade.ExitMs);
        Assert.Equal(entry * quantity * fixture.Options.TakerFee, trade.EntryFee, Tolerance);
        Assert.Equal(target * quantity * fixture.Options.MakerFee, trade.ExitFee, Tolerance);
    }

    [Fact]
    public void SameMoneyThroughSingleSignalEntryPoint()
    {
        var (fixture, _) = SmallCase("funding-LONG-0.01");
        var input = fixture.Prepare();
        var series = ReplayEngine.RunSeries(input);
        var single = ReplayEngine.Run(input);
        Assert.Equal(series.Position, single.Position);
        Assert.Equal(series.FinalBudget, single.FinalBudget);
        Assert.Equal(series.Funding, single.Funding);
        Assert.Equal(series.Minutes.ToArray(), single.Minutes.ToArray());
    }

    [Fact]
    public void SnapshotsAndCoverageDistinguishZeroFromMissing()
    {
        var (fixture, _) = SmallCase("funding-LONG-0");
        var prepared = fixture.Prepare();
        var stamp = fixture.End - PreparedReplay.MinuteMs;
        fixture.Funding[stamp] = 1;
        Assert.Equal(0, ReplayEngine.RunSeries(prepared).Funding);
        Assert.NotEqual(0, ReplayEngine.RunSeries(fixture.Prepare()).Funding);
        var prior = fixture.Start - PreparedReplay.MinuteMs;
        var history = new HistoricalData(
            new[] { new HistoryBar(fixture.Trade[0] with { StartMs = prior }) }.Concat(fixture.Trade.Select(c => new HistoryBar(c))),
            new[] { fixture.Mark[0] with { StartMs = prior } }.Concat(fixture.Mark),
            [KeyValuePair.Create(stamp, 0d)], 4, fixture.Instrument, new Dictionary<int, HistoryBar[]>());
        // This fixture starts at 23:58 UTC. Only midnight is on the four-minute cadence.
        var window = history.Window(fixture.Start, fixture.End);
        Assert.Equal(new FundingCoverage("COMPLETE", 1, 1, 0, 0), window.Coverage);
        var missing = new HistoricalData(
            window.Trade, window.Mark,
            [], 4, fixture.Instrument, new Dictionary<int, HistoryBar[]>());
        Assert.Equal(new FundingCoverage("INCOMPLETE", 0, 1, 1, 0), missing.Window(fixture.Start, fixture.End).Coverage);
        fixture.Funding[stamp] = double.NaN;
        Assert.Throws<ArgumentException>(() => fixture.Prepare());
    }

    [Theory]
    [InlineData(double.NaN, 0)]
    [InlineData(double.PositiveInfinity, 0)]
    [InlineData(0, double.NaN)]
    [InlineData(0, -.1)]
    [InlineData(0, 1.1)]
    public void RejectInvalidMoneyParameters(double slippage, double reinvest)
    {
        var (fixture, _) = SmallCase("ledger");
        var changed = fixture with { Options = fixture.Options with { Slippage = slippage, Reinvest = reinvest } };
        Assert.Throws<ArgumentException>(() => changed.Prepare());
    }

    [Fact]
    public void ReportsFirstMoneyDifference()
    {
        var (fixture, expected) = SmallCase("ledger");
        var actual = ReplayEngine.RunSeries(fixture.Prepare());
        var changed = actual.Minutes.ToArray();
        changed[0] = changed[0] with { Budget = 123 };
        changed[1] = changed[1] with { Funding = 456 };
        var error = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            ReplayComparison.Verify(expected, actual with { Minutes = changed }, fixture.Instrument, withFundingAndBudget: true));
        Assert.Contains("бюджет | Python: 50 | C#: 123", error.Message);
        Assert.Contains("2026-01-01T23:59:00", error.Message);
        Assert.DoesNotContain("456", error.Message);
    }

    [Fact(SkipUnless = nameof(HasArchive), Skip = "NEEDS_DATA: SIMULATOR_MONEY_ARCHIVE")]
    public void HistoryMatchesPython()
    {
        string PathFor(string name) => Path.Combine(Archive!, name);
        string[] scenarios = ["full", "before", "boundary"];
        string[] sides = ["LONG", "SHORT"];
        VerifyManifest(PathFor, scenarios.SelectMany(name => sides.Select(side => $"{name}-{side}.json")
            .Prepend(name + ".json")).ToArray());
        var sources = Environment.GetEnvironmentVariable("SIMULATOR_HISTORY_ARCHIVE")
            ?? throw new InvalidDataException("NEEDS_DATA: SIMULATOR_HISTORY_ARCHIVE");
        var historic = new HistoryFixture(Path.Combine(sources, "full.json")).Load().Data;
        foreach (var name in scenarios)
        {
            var input = MoneyFixture.Read(PathFor(name + ".json"));
            var slice = historic.Window(input.Start, input.End);
            Assert.Equal(input.Trade, slice.ExecutionTrade);
            Assert.Equal(input.Mark, slice.ExecutionMark);
            Assert.Equal(input.Instrument with { PriceScale = 3 }, historic.Instrument);
            Assert.Equal(input.Funding.OrderBy(x => x.Key), historic.Funding.OrderBy(x => x.Key));
            Assert.Equal(name == "full" ? 3942 : 3, slice.ExecutionTrade.Length);
            Assert.Equal(name == "full" ? 9 : 1, slice.Coverage.Observed);
            Assert.Equal("COMPLETE", slice.Coverage.Status);
            foreach (var side in sides)
            {
                var expected = MoneyFixture.Expected(PathFor($"{name}-{side}.json"));
                var actual = ReplayEngine.RunSeries(new(slice.ExecutionTrade, slice.ExecutionMark, input.Start, input.End,
                    input.Signals, historic.Instrument, input.Options with { Side = side }, historic.Funding));
                ReplayComparison.Verify(expected, actual, historic.Instrument, withFundingAndBudget: true);
                Assert.NotNull(actual.Position);
                Assert.Equal(name == "full" && side == "SHORT" ? 6 : 0, actual.Trades.Count);
                if (name == "full" && side == "SHORT")
                    Assert.Equal(1056.8551567051004, actual.FinalBudget, Tolerance);
                if (name is "before" or "boundary")
                    Assert.Equal(name == "boundary" ? 0 : side == "LONG" ? .0251417508 : -.0251417508,
                        actual.Funding, Tolerance);
            }
        }
    }

    private static (MoneyFixture, SeriesResult) SmallCase(string name)
    {
        using var file = JsonDocument.Parse(File.ReadAllBytes(Small("small.json")));
        var row = file.RootElement.EnumerateArray().Single(x => x.GetProperty("name").GetString() == name);
        return (MoneyFixture.Read(row.GetProperty("input")), row.GetProperty("expected").Deserialize<SeriesResult>(S01Fixture.Json)!);
    }

    private static void VerifyManifest(Func<string, string> path, string[] names)
    {
        S01Fixture.VerifyHashes(path, names);
        using var file = JsonDocument.Parse(File.ReadAllBytes(path("manifest.json")));
        Assert.Equal("0025a5d81e891234b09cf956e1665345ade254c2", file.RootElement.GetProperty("pythonCommit").GetString());
    }
}
