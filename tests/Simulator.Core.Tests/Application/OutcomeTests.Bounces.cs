using Simulator.Application.Studies;
using Xunit;
using static Simulator.Application.Studies.PriceStructure;
using static Simulator.Application.Studies.Outcomes;

namespace Simulator.Core.Tests.Application;

public sealed partial class OutcomeTests
{
    private static StructureOptions Options() => new()
    {
        Window = 3, Period = 14, Multiplier = 1, Scales = ["H1"], PercentZones = [1], AtrZones = [1],
        Reversals = [1], Horizons = [4], Depths = [1], BounceDistances = [0.5m, 1], Continuations = [1],
        Costs = [new(1, 1), new(2, 1), new(1, 2), new(3, 1)],
    };

    private static Zone Level(int id, bool top, decimal lower) =>
        new(id, "exact", top, lower, lower + 1, -3, -2, null, [id], null, 0);

    private static Touch Contact(int id, int start, bool above = true) =>
        new(id, start, start + 1, 3, 0, above, false, false, null, []);

    [Fact]
    public void DelayedPublicationSkipsOnlyPartialBarAndUsesLastKnownAtr()
    {
        var scale = Example(Candle(0, 102), Candle(1, 102) with { Known = 3, Atr = 30 },
            Candle(2, 101.5m, 101.5m, 101, 101) with { Known = 4 }, Candle(3, 110), Candle(4, 102),
            Candle(5, 102), Candle(6, 102), Candle(7, 103)) with
        {
            Zones = [Level(0, false, 100)], Contacts = [Contact(0, 2)],
        };
        var first = new Series(scale, null, Token).Bounces(Options()).First();
        Assert.Equal(2, first.Atr);
        var signal = first.Methods[1].Signal!;
        Assert.Equal(7, signal.Through);
        Assert.Equal(1.5m, signal.Favorable);
        Assert.True(signal.Continued);
    }

    [Theory]
    [InlineData(20, 101, "TP")]
    [InlineData(20, 102, "FN")]
    [InlineData(22, 102, "FN")]
    [InlineData(22, 101, null)]
    [InlineData(31, 101, "FN")]
    public void TargetTimeIsNotPublicationTime(int known, int open, string? expected)
    {
        var scale = Example(Candle(0, 102) with { Closed = 10, Known = 10 },
            Candle(10, 101.5m, 101.5m, 101, 101) with { Closed = 20, Known = known },
            Candle(20, 102, 102, 101, open) with { Closed = 30, Known = 32 }) with
        {
            Interval = 10, Zones = [Level(0, false, 100)], Contacts = [Contact(0, 10)],
        };
        var first = new Series(scale, null, Token).Bounces(Options()).First();
        Assert.Equal(expected, first.Methods[1].Classification);
    }

    [Fact]
    public void SameTouchAndSecondaryClock()
    {
        var scale = Example(Candle(0, 102), Candle(1, 101.5m, 101.5m, 101, 101),
            Candle(2, 102.5m, 102.5m, 101.5m, 101.5m), Candle(3, 102), Candle(4, 102), Candle(5, 102))
            with { Zones = [Level(0, false, 100)], Contacts = [Contact(0, 1), Contact(0, 3)] };
        var rows = new Series(scale, null, Token).Bounces(Options()).ToArray();
        Assert.Equal(2, rows.Length);
        Assert.Equal(new[] { "TP", "TP", "FN" }, rows[0].Methods.Select(x => x.Classification));
        Assert.False(rows[1].Reaction);
        var second = Example(Candle(0, 101), Candle(1, 100, 102, 99, 99),
            Candle(2, 101.5m) with { Atr = 9 }, Candle(3, 100), Candle(4, 100), Candle(5, 100))
            with { Zones = [Level(0, false, 98)], Contacts = [Contact(0, 1)] };
        var signals = new Series(second, null, Token).Bounces(Options()).Select(r => r.Methods[1].Signal!).ToArray();
        Assert.True(signals[0].Continued);
        Assert.False(signals[1].Continued);
        Assert.Equal(1.5m, signals[1].Percent);
        Assert.Equal(0.75m, signals[1].Favorable / 2);
    }

    [Fact]
    public void SharedDenominatorsAndExactTies()
    {
        static Bounce Row(params string?[] values) => new(0, 1, 4, 5, 1, 2, 103, null, null, null, "",
            values.Select(v => new Attempt(null, v)).ToArray());
        var rows = new[] { Row("TP","TP","TP"), Row("TP","TP","FN"), Row("TP","TP","FN"), Row("TP","TP","FN"),
            Row("TP","FN","FN"), Row("FP","FP","TN"), Row("FP","FP","TN"), Row("FP","TN","TN"),
            Row("FP","TN","TN"), Row("TN","TN","TN"), Row(null,"TN","TN") };
        Contrast Compare(Bounce[] data, params int[] methods) => CompareSet("exact", 4, 1, data, methods, Options().Costs);
        var triple = Compare(rows, 0, 1, 2);
        Assert.Equal(10, triple.N);
        Assert.Equal(11, Compare(rows, 1, 2).N);
        Assert.Equal(4m / 6, triple.Scores[1].Precision);
        Assert.Equal(0.8m, triple.Scores[1].Recall);
        Assert.Equal(new[] { 0.3m, 0.4m, 0.5m, 0.5m }, triple.Scores[1].Loss);
        Assert.Equal(new[] { 0.5m, 1, 1.5m }, triple.Order.Where(r => r.From == r.To).Select(r => r.At));
        Assert.Equal(1, Assert.Single(triple.Order[3].Order[0]));
        Assert.Empty(Compare([Row(null,"TN")], 0, 1).Order);
        Assert.Equal("equal", Assert.Single(Compare([Row("TN","TN")], 0, 1).Pairs).State);
        Assert.Equal("none", Assert.Single(Compare([Row("FP","TN")], 0, 1).Pairs).State);
        Assert.Null(Compare([Row("FN")], 0).Scores[0].Precision);
        Assert.Null(Compare([Row("FP")], 0).Scores[0].Recall);
    }
}
