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
            new Depth(0, 1, 1, 1, 1, new(pair.Item1, pair.Item2, null, "cutoff", 10), false, 0, pair.Item1)).ToArray();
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
