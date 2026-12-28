using Simulator.Application.Studies;
using Xunit;
using static Simulator.Application.Studies.Comparisons;

using static Simulator.Application.Studies.HypothesisPairs;

namespace Simulator.Core.Tests.Application;

public sealed partial class HypothesisTests
{
    private static Anchor Example(int id, bool y) => new(id, new("H1", "exit", true, 4, 1, "market"),
        id, id, id * 20L, id * 20L + 1, id * 20L + 2, id * 20L + 2, y, null, null, []);

    [Fact]
    public void InteractionsNeedVariationWithinPriceSign()
    {
        var token = TestContext.Current.CancellationToken;
        var rows = Enumerable.Range(0, 4).Select(i =>
            new Factors(Example(i, i is 0 or 3), i / 2, i % 2, i < 2 ? "+" : "-")).ToArray();
        Assert.Null(InteractionFit(rows, rows[0], token));
        var both = rows.Select(r => r with { Stratum = "+" }).Concat(rows.Select(r => r with { Stratum = "-" })).ToArray();
        foreach (var row in both)
        {
            var fit = InteractionFit(both, row, token)!.Value;
            Assert.Equal(0.5m, fit.Base, 9);
            Assert.Equal(row.Anchor.Answer, fit.Variant > fit.Base);
        }
    }

    [Fact]
    public void RsiNeedsConfirmedPivotsAndAnExitBeyondBoundary()
    {
        var scale = new PriceStructure.Scale("M15", 10, [], [new(0, 10, 100, true, 1), new(10, 31, 102, true, 1)],
            [], [], [], [], null);
        var bars = Enumerable.Range(0, 3).Select(i =>
            new PriceStructure.Bar(i * 10, i * 10 + 10, i * 10 + 10, 1, 1, 1, 1, 1)).ToList();
        var values = new[] { 70, 30, 31 }.Select(r =>
            new ComparisonFeatures.Values(null, null, null, null, null, r, null, null, null, null, null, null)).ToArray();
        Assert.Equal(new decimal?[] { 1, 3, null, 1 }, RsiValues(new(), scale, bars, values, 2, 30));
        Assert.Equal(1, RsiValues(new(), scale, bars, values, 2, 31)[2]);
        values[2] = values[2] with { Rsi = 30 };
        Assert.Equal(0, RsiValues(new(), scale, bars, values, 2, 30)[3]);
        Assert.All(RsiValues(new(), scale, bars, values, 2, 29), x => Assert.Null(x));
    }

    [Fact]
    public void FilterCountsAllApproachesAndRetainsMisses()
    {
        var pairs = Enumerable.Range(0, 10).Select(i => Filter(i, i >= 6, i is 0 or 6 or 7 or 8, "level")).ToArray();
        Assert.Equal(0.4m, pairs.Average(p => p.Gain));
        Assert.Equal(0.25m, -pairs.Sum(p => p.Miss) / pairs.Count(p => p.Left == 0));
        var z = new PriceStructure.Zone(1, "exact", false, 100, 100, 0, 1, null, [], 0, 0);
        var other = z with { Lower = 99, Upper = 101 };
        Assert.Null(SelectControl(z, [z, other], 102, 3, new()));
        Assert.Equal(SelectControl(z, [z], 102, 3, new()), SelectControl(z, [z, other with { Known = 4 }], 102, 3, new()));
    }

    [Fact]
    public void DelayedSignalCostsOneMiss()
    {
        static Outcomes.Bounce Row(string? left, string right) => new(0, 1, 4, 5, 1, 1, 1, 2, true, null,
            "horizon", [new(null, left), new(null, right), new(null, right)]);
        var rows = new[] { Row("FN", "FN"), Row("TP", "TP"), Row("FP", "TN") };
        var pairs = rows.Select((r, i) => Confirmation(i, r, HypothesisCatalog.Signals[0])!).ToArray();
        Assert.Equal(1m / 3, pairs.Average(p => p.Gain));
        Assert.Equal(1m, pairs.Sum(p => 2 * p.Miss + p.False));
        Assert.Equal(2m, pairs.Sum(p => p.Miss + 2 * p.False));
        Assert.Null(Confirmation(0, Row(null, "TP"), HypothesisCatalog.Signals[0]));
        Assert.NotNull(Confirmation(0, Row(null, "TP"), HypothesisCatalog.Signals[2]));
    }
}
