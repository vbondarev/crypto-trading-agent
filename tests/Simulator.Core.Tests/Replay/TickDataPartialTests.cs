using Simulator.Core.History;
using Simulator.Core.Replay;
using Simulator.Core.Veles;
using Xunit;

namespace Simulator.Core.Tests.Replay;

public sealed class TickDataPartialTests
{
    private const long Start = 60_000;
    private const long End = 180_000;
    private const string Symbol = "SOLUSDT";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ANewTakeCanOnlyFillOnALaterRecordEvenAtEqualTimestamps(bool higherPriceFirst)
    {
        var events = new List<GridEvent>();
        var first = higherPriceFirst ? 102m : 101m;
        var second = higherPriceFirst ? 101m : 102m;
        var input = Prepare([Tick(120.5678m, first), Tick(120.5678m, second), Tick(130m, 100)]);
        var result = ReplayEngine.RunSeries(input, events.Add);
        var activations = events.Where(e => e.Kind == "take_activated").ToArray();
        Assert.Collection(activations,
            e => { Assert.Equal(60.1234m, e.TradeTickTimeSeconds); Assert.Equal(101d, e.Price); Assert.Equal(.5, e.Quantity); },
            e => { Assert.Equal(120.5678m, e.TradeTickTimeSeconds); Assert.Equal(102d, e.Price); Assert.Equal(.5, e.Quantity); });
        var takes = events.Where(e => e.Kind == "take").ToArray();
        Assert.Equal(101d, takes[0].Price);
        Assert.Equal(120.5678m, takes[0].Leg!.TradeTickTimeSeconds);
        Assert.Equal(120_000, takes[0].BarStartMs);
        if (higherPriceFirst)
        {
            Assert.Single(takes);
            Assert.Equal(.5, result.Position?.Quantity);
            Assert.Empty(result.Trades);
        }
        else
        {
            Assert.Equal(2, takes.Length);
            Assert.Equal(102d, takes[1].Price);
            Assert.Null(result.Position);
            Assert.Equal(2, Assert.Single(result.Trades).ExitLegs.Count);
        }

        var repeated = new List<GridEvent>();
        ReplayEngine.RunSeries(input, repeated.Add);
        Assert.Equal(events, repeated);
    }

    [Fact]
    public void ArchivedOpenValidatesRangeButDoesNotTriggerTakeAndRightBoundaryDefersSignal()
    {
        var events = new List<GridEvent>();
        var input = Prepare([Tick(120.5m, 100)], open: 105, signals: [Start, End]);
        var result = ReplayEngine.RunSeries(input, events.Add);
        Assert.Empty(events.Where(e => e.Kind == "take"));
        Assert.Equal(1d, result.Position?.Quantity);
        Assert.Equal("position_open", result.Signals[^1].Reason);
        Assert.Empty(result.DeferredActions);
        var outside = ReplayEngine.RunSeries(Prepare([Tick(120.5m, 100)], signals: [End]));
        Assert.Null(outside.Position);
        Assert.Equal("entry", Assert.Single(outside.DeferredActions).Action);
        Assert.Equal("next_open_outside_window", Assert.Single(outside.Signals).Reason);
    }

    [Theory]
    [InlineData(null, 2)]
    [InlineData(1, 1)]
    public void OneRecordCanFillOnlyTheAddOrdersAlreadyActiveAtItsStart(int? maxResting, int expectedAdds)
    {
        var events = new List<GridEvent>();
        var grid = new GridOptions([0, .10, .20], [1, 1, 1], "CUSTOM", MaxRestingLimits: maxResting);
        var report = ReplayEngine.RunReport(Prepare([Tick(120.5m, 79), Tick(121m, 100)], grid: grid),
            null, null, events.Add);
        var position = Assert.IsType<OpenPosition>(report.Replay.Position);
        Assert.Single(position.ExitLegs);
        Assert.Null(report.Statistics.VelesOpenMpu);
        var adds = events.Where(e => e is { Kind: "fill", Decision: "add" }).ToArray();
        Assert.Equal(expectedAdds, adds.Length);
        Assert.Equal(90d, adds[0].Price);
        if (expectedAdds == 2)
        {
            Assert.Equal(80d, adds[1].Price);
        }

        Assert.All(adds, e => Assert.Equal(120.5m, e.TradeTickTimeSeconds));
    }

    [Fact]
    public void VelesOpenMpuUsesExactMarketFillPrice()
    {
        var report = ReplayEngine.RunReport(Prepare([Tick(120m, 101.5m), Tick(121m, 90)], entryPrice: 100.005m));
        var mpu = Assert.IsType<VelesTickOpenMpu>(report.Statistics.VelesOpenMpu);
        Assert.Equal(100.005m, mpu.InitialFillPrice);
        Assert.Equal(10.005m * mpu.InitialFillQuantity, mpu.LossUsdt);
    }

    [Fact]
    public void SeveralPartialTakesDoNotPublishVelesOpenMpu()
    {
        var report = ReplayEngine.RunReport(Prepare([Tick(120m, 101), Tick(121m, 102), Tick(122m, 90)],
            takes: [new(.01, .2), new(.02, .3), new(.10, .5)]));
        var position = Assert.IsType<OpenPosition>(report.Replay.Position);
        Assert.Equal(1, position.FilledOrders);
        Assert.Equal(2, position.ExitLegs.Count);
        Assert.Null(report.Statistics.VelesOpenMpu);
    }

    [Fact]
    public void MissingMinuteCannotFallbackToCandle()
    {
        var input = Prepare([Tick(120.5m, 100)], includeSecond: false);
        var error = Assert.Throws<InvalidDataException>(() => ReplayEngine.RunSeries(input));
        Assert.Contains("120000", error.Message);
    }

    [Theory]
    [InlineData("wrong-market")]
    [InlineData("wrong-order")]
    [InlineData("right-boundary")]
    public void MalformedTickBatchIsRejected(string defect)
    {
        TradeTick[] ticks = defect switch
        {
            "wrong-market" => [Tick(120m, 100) with { Symbol = "SOLUSDT-SPOT" }],
            "wrong-order" => [Tick(121m, 100), Tick(120m, 100)],
            _ => [Tick(180m, 100)],
        };
        var error = Assert.Throws<InvalidDataException>(() => Prepare(ticks));
        Assert.Contains("120000", error.Message);
    }

    private static TradeTick Tick(decimal time, decimal price) => new(time, Symbol, price, 1);

    private static PreparedReplay Prepare(TradeTick[] second, double open = 100, bool includeSecond = true, long[]? signals = null,
        GridOptions? grid = null, TakeProfitLevel[]? takes = null, decimal entryPrice = 100)
    {
        var price = (double)entryPrice;
        var firstBar = new Candle(Start, price, price, price, price);
        var secondBar = new Candle(120_000, open, Math.Max(open, (double)second.Max(t => t.Price)),
            Math.Min(open, (double)second.Min(t => t.Price)), (double)second[^1].Price);
        List<TradeTickBatch> batches = [new(Start, [Tick(60.1234m, entryPrice)])];
        if (includeSecond)
        {
            batches.Add(new(120_000, second));
        }

        var options = new ReplayOptions(grid is null ? 100 : 300, 1, .0002, .00055, 0, Calculation: "Tick Data", Exit: "partial")
        {
            Grid = grid ?? new([0], [1], "CUSTOM"),
            PartialExit = new(takes ?? [new(.01, .5), new(.02, .5)]),
        };
        return new([new(firstBar, 1), new(secondBar, second.Length)], [firstBar, secondBar], Start, End,
            signals ?? [Start], new(.01m, .1, .1, 1), options, null, null, Symbol, batches);
    }
}
