using Xunit;
using static Simulator.Application.Studies.PriceStructure;
using static Simulator.Application.Studies.Outcomes;

namespace Simulator.Core.Tests.Application;

public sealed partial class OutcomeTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static Bar Candle(int i, decimal c, decimal? high = null, decimal? low = null, decimal? open = null) =>
        new(i, i + 1, i + 1, open ?? c, high ?? c, low ?? c, c, 2);

    private static Scale Example(params Bar[] bars) => new("H1", 1,
        bars.Select(b => new Observation(b, new(null, null, ""), new(null, null, ""), null, null)).ToArray(),
        [new(-2, 1, 100, true, 2)], [], [], [], [], null);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OneAnchorSeveralClocks(bool top)
    {
        decimal[] prices = [99.5m, 98, 98.5m, 97, 95, 100];
        var scale = Example(prices.Select((c, i) => Candle(i, top ? c : 200 - c)).ToArray());
        var data = new Series(scale with { Points = [new(-2, 1, 100, top, 2)] }, null, Token);
        var facts = data.Pullbacks([0.5m, 1, 2, 3, 5]).ToArray();
        Assert.Equal(new int?[] { 5, 4, 4, 2, 1 }, facts.Select(f => f.Recovery.Delay));
        Assert.Single(facts, f => f.Recovery.By(4) == false);
        Assert.Equal(1, facts[1].Units);
        Assert.Equal(2, facts[1].Percent);
    }

    [Theory]
    [InlineData(true, 90, 8, 1)]
    [InlineData(false, 110, 8, 1)]
    [InlineData(true, 100, 0, 0)]
    [InlineData(false, 99, 0, 0)]
    public void RecoveryUsesOnlyProvenOpeningMove(bool top, int open, int adverse, int bottom)
    {
        var scale = Example(Candle(0, top ? 98 : 102), Candle(1, 100, 115, 85, open))
            with { Points = [new(-2, 1, 100, top, 2)] };
        var fact = Assert.Single(new Series(scale, null, Token).Pullbacks([2]));
        Assert.Equal(1, fact.Recovery.Delay);
        Assert.Equal((decimal)adverse, fact.Adverse);
        Assert.Equal(bottom, fact.Bottom);
    }

    [Fact]
    public void EarlierBottomSurvivesRecovery()
    {
        var scale = Example(Candle(0, 98), Candle(1, 92, 94, 88), Candle(2, 100, 100, 85, 90));
        var fact = Assert.Single(new Series(scale, null, Token).Pullbacks([2]));
        Assert.Equal(10m, fact.Adverse);
        Assert.Equal(1, fact.Bottom);
    }

    [Fact]
    public void FreshnessAndLateRecovery()
    {
        var bars = Enumerable.Range(0, 27).Select(i => Candle(i, i == 26 ? 100 : 98)).ToArray();
        bars[1] = Candle(1, 98, 100);
        var scale = Example(bars) with { Points = [new(-1, 2, 100, true, null)] };
        var fact = Assert.Single(new Series(scale, null, Token).Pullbacks([1]));
        Assert.Null(fact.Units);
        Assert.Equal(25, fact.Recovery.Delay);
        Assert.All(new[] { 4, 12, 24 }, h => Assert.False(fact.Recovery.By(h)));
        bars[1] = Candle(1, 98, 101);
        Assert.Empty(new Series(Example(bars) with { Points = scale.Points }, null, Token).Pullbacks([1]));
        var gap = new Series(Example(Candle(0, 99), Candle(2, 95)), null, Token);
        Assert.Equal("gap", Assert.Single(gap.Pullbacks([1, 5])).Recovery.Stop);
    }

    [Fact]
    public void UnknownBoundsAndCompetingRisk()
    {
        var cases = Enumerable.Range(0, 10).Select(i => i < 3 ? new Watch(i, i + 1, i + 1, "hit", 12)
            : new Watch(i, i < 8 ? i + 4 : i, null, "cutoff", 14));
        var rate = Assert.Single(Describe(cases, [4]).Rates);
        Assert.Equal((0.3m, 0.5m), (rate.Lower, rate.Upper));
        var table = Describe([new(0, 1, 1, "hit", 1), new(0, 1, null, "delisted", 1),
            new(0, 2, 2, "hit", 2), new(0, 4, null, "cutoff", 4)], [4], true);
        Assert.Equal(0.5m, table.AtRisk[1].Probability);
        Assert.Equal(2, table.Q50);
        Assert.Null(table.Q75);
    }
}
