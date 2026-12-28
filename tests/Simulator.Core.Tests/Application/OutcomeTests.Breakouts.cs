using Xunit;
using static Simulator.Application.Studies.PriceStructure;
using static Simulator.Application.Studies.Outcomes;

namespace Simulator.Core.Tests.Application;

public sealed partial class OutcomeTests
{
    [Fact]
    public void ConnectedWindowsAreTransitiveAndBreakAtAGap()
    {
        var scale = Example(Enumerable.Range(0, 10).Select(i => Candle(i, 100)).ToArray());
        var depths = new[] { (0, 2), (2, 4), (4, 6), (7, 9) }.Select(pair =>
            new Depth(pair.Item1, 1, 1, 1, 1, new(pair.Item1, pair.Item2, null, "cutoff", 10), false, 0, pair.Item1)).ToArray();
        var rows = Connect([(scale, new Result(depths, [], [], [], [], []))], Token);
        Assert.Single(rows.Take(3).Select(x => x.Group).Distinct());
        Assert.NotEqual(rows[0].Group, rows[3].Group);
    }

    [Fact]
    public void ExtendedHistoryDoesNotDuplicateThresholds()
    {
        var scale = Example(Enumerable.Range(0, 2048).Select(i => Candle(i, i % 4 == 0 ? 95 : 99)).ToArray())
            with { Zones = [Level(0, false, 90), Level(1, true, 100)] };
        var facts = Evaluate(scale, Options(), null, Token);
        Assert.Single(facts.Depths);
        Assert.Empty(facts.Exits);
        Assert.Equal(2047, facts.Depths[0].Recovery.Length);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void OnlyReplacementOfTestedEdgeCancelsPendingApproach(bool up, bool replaceTested)
    {
        var top = up == replaceTested;
        var lower = Level(0, false, 90);
        var upper = Level(1, true, 100);
        var scale = Example(Candle(0, 95), Candle(1, up ? 100.5m : 90.5m), Candle(2, up ? 102 : 89)) with
        {
            Zones = [lower with { Until = top ? null : 2 }, upper with { Until = top ? 2 : null },
                Level(2, top, top ? 100 : 90) with { Known = 2 }],
        };
        var rows = new Series(scale, null, Token).Breakouts(Options()).Where(x => x.Up == up).ToArray();
        if (replaceTested)
        {
            Assert.Empty(rows);
        }
        else
        {
            Assert.Equal(up ? 0 : 1, Assert.Single(rows).Opposite);
        }
    }

    [Fact]
    public void SeniorScaleSharesOneAnchorAcrossDisjointClocks()
    {
        var scale = Example(Candle(0, 99), Candle(1, 100), Candle(2, 98), Candle(3, 100)) with { Name = "D1" };
        var options = Options();
        options.Depths = [1, 2];
        var result = Evaluate(scale, options, null, Token);
        Assert.Equal(2, result.Depths.Length);
        Assert.Single(Connect([(scale, result)], Token).Select(x => x.Group).Distinct());
        var stale = scale with { Points = [new(-1, 3, 99, true, 1)] };
        Assert.Empty(Evaluate(stale, options, null, Token).Depths);
    }

    [Fact]
    public void DelayedPreviousBarCanStillProveCorridorAtTheClose()
    {
        var scale = Example(Candle(0, 95) with { Closed = 10, Known = 11 },
            Candle(10, 102) with { Closed = 20, Known = 21 }) with
        {
            Interval = 10, Zones = [Level(0, false, 90), Level(1, true, 100)],
        };
        Assert.NotNull(Assert.Single(new Series(scale, null, Token).Breakouts(Options())).Return);
    }

    [Fact]
    public void AccumulatedIncidenceReachesHalfBeforeAnyCensoring()
    {
        var scale = Example(Candle(0, 90), Candle(1, 90, 110), Candle(2, 90, 120),
            Candle(3, 90), Candle(4, 90)) with
        {
            Points = [new(-4, 1, 110, true, 2), new(-3, 1, 120, true, 2),
                new(-2, 2, 140, true, 2), new(-1, 4, 130, true, 2)],
        };
        var result = Evaluate(scale, Options(), new Delisting(5, 6, "official"), Token);
        var curve = Assert.Single(result.Rates).Distribution;
        Assert.Equal(1, curve.AtRisk[0].Delisted);
        Assert.Equal(1, curve.AtRisk[0].Hits);
        Assert.Equal(0.5m, curve.AtRisk[1].Probability);
        Assert.Equal(2, curve.Q50);
        Assert.Null(curve.Q75);
        var missing = Evaluate(scale, Options(), null, Token);
        Assert.NotNull(Assert.Single(missing.Rates).Distribution.Limitation);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void ReturnAndContinuationAreSeparate(bool returns, bool reaches)
    {
        foreach (var up in new[] { true, false })
        {
            var bars = new[] { Candle(0, 95), Candle(1, 102, 110), Candle(2, 103),
                Candle(3, returns ? 99 : 103, reaches ? 104 : 103), Candle(4, returns ? 95 : 103, returns ? 106 : 103),
                Candle(5, returns ? 95 : 103) };
            var scale = Example(up ? bars : bars.Select((b, i) => Candle(i, 191 - b.Close, 191 - b.Low, 191 - b.High)).ToArray())
                with { Zones = [Level(0, false, 90), Level(1, true, 100)] };
            var exit = Assert.Single(new Series(scale, null, Token).Breakouts(Options()), x => !x.Wick);
            var path = Assert.Single(exit.Paths);
            Assert.Equal(returns, path.Returned);
            Assert.Equal(reaches, path.Targets[0].Reached);
            Assert.Equal(returns ? 4 : reaches ? 2 : 1, path.FullExtra);
            Assert.Equal(reaches ? 2 : 1, path.Extra);
        }
    }

    [Fact]
    public void JumpIsNotReturnAndMissingIsNotNegative()
    {
        var scale = Example(new[] { 95, 100, 101, 102, 103, 100, 89, 99 }.Select((c, i) => Candle(i, c)).ToArray())
            with { Zones = [Level(0, false, 90), Level(1, true, 100)] };
        Exit First(Scale s) => new Series(s, null, Token).Breakouts(Options()).First(x => x.Up);
        var exit = First(scale);
        Assert.Equal(3, exit.Start);
        Assert.Equal(6, exit.Jump);
        Assert.Equal(7, exit.Return?.Hit);
        var early = First(scale with { Samples = scale.Samples[..4] });
        Assert.Null(early.Paths[0].Returned);
        Assert.Null(early.Paths[0].Targets[0].Reached);
        Assert.Null(First(scale with { Zones = [scale.Zones[1]] }).Return);
        var result = Evaluate(scale, Options(), null, Token);
        var links = Connect([(scale, result)], Token);
        Assert.NotEmpty(links);
        Assert.Equal(result.Depths.Length + result.Bounces.Length + result.Exits.Length, links.Length);
    }
}
