using System.Text.Json;
using Simulator.Core;
using Xunit;

namespace Simulator.Core.Tests;

public sealed class TradeTickTests
{
    private static string Small(string file) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "S02.07", file);
    private static string? Archive => Environment.GetEnvironmentVariable("SIMULATOR_TICK_ARCHIVE");
    public static bool HasArchive => !string.IsNullOrWhiteSpace(Archive);
    private const double Tolerance = S01Fixture.MoneyTolerance;

    public static TheoryData<string> Cases()
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Small("small.json")));
        var cases = new TheoryData<string>();
        foreach (var row in doc.RootElement.EnumerateArray())
            cases.Add(row.GetProperty("name").GetString()!);
        return cases;
    }

    [Fact]
    public void SyntheticInputsMatchManifest() => VerifyManifest(Small, ["small.json"]);

    [Theory]
    [MemberData(nameof(Cases))]
    public void SyntheticCasesMatchPython(string name)
    {
        var (fixture, expected) = Case(name);
        Compare(fixture.Prepare(), expected, fixture.Options);
    }

    [Theory]
    [InlineData("sub-ms-take-first", "take_first", "TP", 105, .105)]
    [InlineData("sub-ms-stop-first", "stop_priority", "STOP", 95, .19)]
    [InlineData("equal-take-first-in-file", "stop_priority", "STOP", 95, .19)]
    [InlineData("equal-stop-first-in-file", "stop_priority", "STOP", 95, .19)]
    public void StrictDecimalTimeDeterminesTheCandleExit(string name, string decision, string reason, double price,
        double exitFee)
    {
        var (fixture, _) = Case(name);
        var events = new List<GridEvent>();
        var result = ReplayEngine.RunSeries(fixture.Prepare(), events.Add);
        var tickOrder = Assert.Single(events, e => e.Kind == "trade_tick_order");
        Assert.Equal(decision, tickOrder.Decision);
        var trade = Assert.Single(result.Trades);
        Assert.Equal(tickOrder.TimeMs, trade.ExitMs);
        Assert.Equal(fixture.Trade[3].StartMs, trade.ExitMs);
        Assert.Equal(reason, trade.Reason);
        Assert.Equal(price, trade.ExitPrice, Tolerance);
        Assert.Equal(exitFee, trade.ExitFee, Tolerance);
        Assert.Equal(-1.02, trade.Funding, Tolerance);
        Assert.Equal("opened", result.Signals[^1].Reason);
    }

    [Fact]
    public void OpeningPriceCanDifferFromTheFirstTradeAndPreparedTicksAreCopied()
    {
        var (fixture, expected) = Case("sub-ms-take-first");
        var minute = Assert.Single(fixture.TickMinutes!);
        Assert.NotEqual(fixture.Trade[2].Open, (double)minute.Ticks[0].Price);
        var prepared = fixture.Prepare();
        Array.Clear(minute.Ticks);
        Compare(prepared, expected, fixture.Options);
    }

    [Fact]
    public void MismatchingTickDecisionIsReportedBeforeALaterBudgetMismatch()
    {
        var (fixture, expected) = Case("sub-ms-take-first");
        var index = Array.FindIndex(expected.Events, e => e.Kind == "trade_tick_order");
        var decision = expected.Events[index];
        expected.Events[index] = decision with { Decision = "stop_priority" };
        expected = expected with { Series = expected.Series with { FinalBudget = 999 } };
        var error = Assert.Throws<ReplayComparison.Mismatch>(() => Compare(fixture.Prepare(), expected, fixture.Options));
        Assert.Equal(decision.TimeMs, error.Time);
        Assert.Contains("решение", error.Message);
    }

    [Fact]
    public void RejectsWrongMarketVolumePricesTimesAndDuplicateMinutes()
    {
        var (fixture, _) = Case("sub-ms-take-first");
        var minute = Assert.Single(fixture.TickMinutes!);
        var bars = fixture.Trade.Select(c => new HistoryBar(c, c.StartMs == minute.StartMs ? minute.Volume : 0)).ToArray();
        var original = new TradeTickBatch(minute.StartMs, minute.Ticks);
        PreparedReplay Prepare(TradeTickBatch[] batches, string symbol = "TESTUSDT", HistoryBar[]? trade = null) =>
            new(trade ?? bars, fixture.Mark, fixture.Start, fixture.End, fixture.Signals, fixture.Instrument, fixture.Options,
                fixture.Funding, fixture.Actions, symbol, batches);

        Assert.Throws<InvalidDataException>(() => Prepare([original], "OTHERUSDT"));
        var changedVolume = bars.ToArray();
        changedVolume[2] = changedVolume[2] with { Volume = minute.Volume + 1 };
        Assert.Throws<InvalidDataException>(() => Prepare([original], trade: changedVolume));
        Assert.Throws<InvalidDataException>(() => Prepare([original, original]));
        Assert.Throws<InvalidDataException>(() => Prepare([original with { StartMs = fixture.End }]));
        Assert.Throws<InvalidDataException>(() => Prepare([original with { StartMs = minute.StartMs + 1 }]));
        Assert.Throws<InvalidDataException>(() => Prepare([original with { Trades = [] }]));

        var time = minute.StartMs / 1000m;
        TradeTick[] malformed =
        [
            minute.Ticks[0] with { TimeSeconds = time - .0001m },
            minute.Ticks[0] with { TimeSeconds = time + 60 },
            minute.Ticks[0] with { TimeSeconds = minute.Ticks[1].TimeSeconds + .00001m },
            minute.Ticks[0] with { Price = 0 },
            minute.Ticks[0] with { Price = 107 },
            minute.Ticks[0] with { Price = 93 },
            minute.Ticks[0] with { Quantity = 0 },
            minute.Ticks[0] with { Symbol = "OTHERUSDT" },
        ];
        foreach (var first in malformed)
            Assert.Throws<InvalidDataException>(() => Prepare([original with { Trades = [first, .. minute.Ticks[1..]] }]));

        var final = minute.Ticks[^1] with { Price = minute.Ticks[^1].Price + .01m };
        Assert.Throws<InvalidDataException>(() => Prepare([original with { Trades = [.. minute.Ticks[..^1], final] }]));
    }

    [Fact(SkipUnless = nameof(HasArchive), Skip = "NEEDS_DATA: SIMULATOR_TICK_ARCHIVE")]
    public void HistoricalMinutesMatchPythonWithAndWithoutTrades()
    {
        string PathFor(string name) => Path.Combine(Archive!, name);
        string[] labels = ["take-first", "stop-first", "take-first-candle", "stop-first-candle"];
        VerifyManifest(PathFor, labels.SelectMany(x => new[] { x + ".json", x + "-expected.json" }).ToArray());
        var root = Environment.GetEnvironmentVariable("SIMULATOR_HISTORY_ARCHIVE")
            ?? throw new InvalidDataException("NEEDS_DATA: SIMULATOR_HISTORY_ARCHIVE");
        var source = new HistoryFixture(Path.Combine(root, "full.json")).Load();
        foreach (var label in labels)
        {
            var fixture = MoneyFixture.Read(PathFor(label + ".json"));
            var expected = GridExpectation.Read(PathFor(label + "-expected.json"));
            var slice = source.Data.Window(fixture.Start, fixture.End);
            var trade = slice.Trade.Where(bar => bar.Prices.StartMs >= fixture.Start).ToArray();
            Assert.Equal(fixture.Trade, slice.ExecutionTrade);
            Assert.Equal(fixture.Mark, slice.ExecutionMark);
            Assert.Equal(fixture.Instrument with { PriceScale = 3 }, source.Data.Instrument);
            Assert.Equal(fixture.Funding.OrderBy(x => x.Key), source.Data.Funding.OrderBy(x => x.Key));
            Assert.Equal(fixture.MarketSymbol, source.Instrument.GetProperty("symbol").GetString());
            foreach (var minute in fixture.TickMinutes!)
                Assert.Equal(trade[(minute.StartMs - fixture.Start) / PreparedReplay.MinuteMs].Volume, minute.Volume);
            var result = Compare(fixture.PrepareWithTicks(trade, slice.ExecutionMark, source.Data.Funding, fixture.Options),
                expected, fixture.Options);
            Assert.Equal(3942, result.Minutes.Count);
            Assert.Equal(new FundingCoverage("COMPLETE", 9, 9, 0, 0), slice.Coverage);
        }
    }

    private static SeriesResult Compare(PreparedReplay prepared, GridExpectation expected, ReplayOptions options)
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
