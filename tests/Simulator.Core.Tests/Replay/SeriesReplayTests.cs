using System.Text.Json;
using Simulator.Application.Storage;
using Simulator.Core.Replay;
using Simulator.Core.Tests.Fixtures;
using Xunit;

namespace Simulator.Core.Tests.Replay;

public sealed class SeriesReplayTests
{
    private const double Tolerance = S01Fixture.MoneyTolerance;
    private const long Start = 1_767_225_600_000;
    private const long Minute = PreparedReplay.MinuteMs;

    private static string PathFor(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "S02.01", name);

    private static SeriesResult ReadExpected(string side) =>
        JsonSerializer.Deserialize<SeriesResult>(File.ReadAllBytes(PathFor($"{side}-expected.json")), S01Fixture.Json)!;

    [Fact]
    public void FrozenInputsMatchManifest() =>
        S01Fixture.VerifyHashes(PathFor, ["input.json", "LONG-expected.json", "SHORT-expected.json", "edges.json"]);

    [Theory]
    [InlineData("LONG", 102, 1.849, 3.698, 3.498, 0.402, 1)]
    [InlineData("SHORT", 98, 1.851, 3.702, 3.502, 0.398, -1)]
    public void SeriesMatchesReferenceAndManualLedger(string side, double price, double net, double realized,
        double total, double fees, int sign)
    {
        using var file = JsonDocument.Parse(File.ReadAllBytes(PathFor("input.json")));
        var input = S01Fixture.Prepare(file.RootElement, side);
        var result = ReplayEngine.RunSeries(input);
        ReplayComparison.Verify(ReadExpected(side), result, input.Instrument);
        Assert.Equal(2, result.Trades.Count);
        for (var i = 0; i < 2; i++)
        {
            var trade = result.Trades[i];
            Assert.Equal(Start + i * 2 * Minute, trade.EntryMs);
            Assert.Equal(trade.EntryMs + 2 * Minute, trade.ExitMs);
            Assert.Equal(price, trade.ExitPrice);
            Assert.Equal(1, trade.Quantity);
            Assert.Equal(2, trade.PricePnl);
            Assert.Equal(net, trade.Net, Tolerance);
        }
        Assert.Equal(1, result.Missed);
        Assert.Equal(0, result.SameBarReentriesBlocked);
        Assert.Equal(new SignalOutcome(Start + Minute, "position_open"), result.Signals[1]);
        Assert.All(result.Minutes, minute => Assert.Equal(sign, minute.Quantity));
        var open = Assert.IsType<OpenPosition>(result.Position);
        Assert.Equal(Start + 4 * Minute, open.EntryMs);
        Assert.Equal(1, open.Quantity);
        Assert.Equal(-0.2, open.Net, Tolerance);
        Assert.Equal(realized, result.Realized, Tolerance);
        Assert.Equal(total, result.TotalNet, Tolerance);
        Assert.Equal(fees, result.Fees, Tolerance);
    }

    public static TheoryData<string, string> Boundaries()
    {
        var cases = new TheoryData<string, string>();
        using var file = JsonDocument.Parse(File.ReadAllBytes(PathFor("edges.json")));
        foreach (var row in file.RootElement.EnumerateArray())
        {
            foreach (var side in new[] { "LONG", "SHORT" })
            {
                cases.Add(row.GetProperty("name").GetString()!, side);
            }
        }

        return cases;
    }

    [Theory]
    [MemberData(nameof(Boundaries))]
    public void EdgeMatchesReference(string name, string side)
    {
        using var file = JsonDocument.Parse(File.ReadAllBytes(PathFor("edges.json")));
        var row = file.RootElement.EnumerateArray().Single(r => r.GetProperty("name").GetString() == name);
        var input = S01Fixture.Prepare(row.GetProperty("input"), side);
        var result = ReplayEngine.RunSeries(input);
        ReplayComparison.Verify(row.GetProperty(side).Deserialize<SeriesResult>(S01Fixture.Json)!, result, input.Instrument);
        if (name == "lastTake")
        {
            Assert.Equal(1, result.Missed);
            Assert.Equal(1, result.SameBarReentriesBlocked);
            Assert.Single(result.Trades);
            Assert.Equal("same_bar_reentry_blocked", result.Signals[1].Reason);
        }
        if (name is "deferred" or "quantity" or "notional")
        {
            Assert.Equal(name == "deferred" ? "next_open_outside_window" : "grid_rejected",
                Assert.Single(result.Signals).Reason);
            Assert.Equal(0, result.Missed);
            Assert.Equal(0, result.SameBarReentriesBlocked);
            Assert.Equal(0, result.Fees);
            Assert.Null(result.Position);
        }
    }

    [Fact]
    public void SignalsAreValidatedCopiedAndDeduplicated()
    {
        Candle[] bars = [new(Start, 100, 101, 99, 100)];
        PreparedReplay Prepare(long[] signals) => new(bars, bars, Start, Start + Minute, signals,
            new(0.01m, 0.01, 0.01, 1), new(100, 1, 0.0005, 0.001, 0.02));

        long[] times = [Start + Minute, Start, Start];
        var input = Prepare(times);
        Array.Clear(times);
        Assert.Equal(new[] { Start, Start + Minute }, ReplayEngine.RunSeries(input).Signals.Select(s => s.TimeMs));
        Assert.Throws<ArgumentException>(() => ReplayEngine.Run(input));
        Assert.Throws<ArgumentException>(() => Prepare([Start - Minute]));
        Assert.Throws<ArgumentException>(() => Prepare([Start + 1]));
        Assert.Throws<ArgumentException>(() => Prepare([Start + 2 * Minute]));
    }

    [Fact]
    public void FirstMismatchIdentifiesChangedOrMissingSecondTrade()
    {
        var expected = ReadExpected("LONG");
        var first = expected.Trades[0];
        var second = expected.Trades[1];
        var instrument = new InstrumentRules(0.01m, 0.01, 0.01, 1);
        var changed = expected with { Trades = [first, second with { ExitPrice = 103 }] };
        var error = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ReplayComparison.Verify(expected, changed, instrument));
        Assert.Contains("00:04:00", error.Message);
        Assert.Contains("выход #2 цена", error.Message);
        Assert.Contains("Эталон: 102 | C#: 103", error.Message);
        var missing = expected with { Trades = [first] };
        error = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => ReplayComparison.Verify(expected, missing, instrument));
        Assert.Contains("00:02:00", error.Message);
        Assert.Contains("Эталон: вход | C#: нет", error.Message);
    }
}
