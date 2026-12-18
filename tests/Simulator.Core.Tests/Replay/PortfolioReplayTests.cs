using Xunit;

namespace Simulator.Core.Tests.Replay;

public sealed class PortfolioReplayTests
{
    private static readonly string[] Coverage = ["account", "positions", "active_orders", "conditional_orders", "bots", "grid"];

    private static (string Status, string? Gap) Gate(string[]? scope = null, int age = 60, int mark = 30, int ttl = 120, int? fillAge = null)
    {
        if (Coverage.Except(scope ?? Coverage).Any())
        {
            return ("NEEDS_DATA", "INCOMPLETE_ACCOUNT_SCOPE");
        }

        if (age is < 0 or > 300)
        {
            return ("RECHECK", "observed_at");
        }

        if (mark < 0 || mark > ttl)
        {
            return ("RECHECK", "mark_at");
        }

        if (fillAge >= 0 && fillAge < age)
        {
            return ("RECHECK", "ACCOUNT_CHANGED");
        }

        return ("PASS", null);
    }

    [Fact]
    public void FreshSnapshot() => Assert.Equal(("PASS", (string?)null), Gate());

    [Fact]
    public void MissingConditionalOrders() =>
        Assert.Equal(("NEEDS_DATA", "INCOMPLETE_ACCOUNT_SCOPE"), Gate(Coverage.Except(["conditional_orders"]).ToArray()));

    [Fact]
    public void StaleAndAdaptiveMark()
    {
        Assert.Equal(("RECHECK", "mark_at"), Gate(mark: 121));
        Assert.Equal(("RECHECK", "mark_at"), Gate(ttl: 20));
    }

    [Fact]
    public void PartialFillInvalidatesSnapshot() => Assert.Equal(("RECHECK", "ACCOUNT_CHANGED"), Gate(fillAge: 1));

    [Fact]
    public void T02Boundary()
    {
        Assert.Equal("PASS", Gate(age: 300).Status);
        Assert.Equal("RECHECK", Gate(age: 301).Status);
    }

    private readonly Dictionary<string, (int Filled, int Remaining, string State, string Owner)> orders = new()
    {
        ["a"] = (3, 2, "OPEN", "bot-1"),
        ["b"] = (0, 2, "CONDITIONAL", "bot-1"),
        ["c"] = (1, 0, "FILLED", "bot-1"),
    };

    private (int Current, int Future, string[] Unresolved) Reconcile(int[] positions, int[] planned, Dictionary<string, string> links)
    {
        var unresolved = links.Where(x => !orders.TryGetValue(x.Key, out var item) || item.Owner != x.Value);
        var leaves = orders.Values.Where(x => x.State is "OPEN" or "CONDITIONAL").Sum(x => x.Remaining);
        return (positions.Sum(), leaves + planned.Sum(), unresolved.Select(x => x.Key).ToArray());
    }

    [Fact]
    public void ReconcilePartialFillAndFutureObligations()
    {
        var r = Reconcile([4], [3], orders.Keys.ToDictionary(k => k, _ => "bot-1"));
        Assert.Equal((4, 7), (r.Current, r.Future));
        Assert.Empty(r.Unresolved);
    }

    [Fact]
    public void UnprovedOwnerKeepsObligation()
    {
        var r = Reconcile([4], [3], new() { ["a"] = "other" });
        Assert.Equal((4, 7), (r.Current, r.Future));
        Assert.Equal("a", Assert.Single(r.Unresolved));
    }

    [Fact]
    public void DistinctExchangeIdsAndFullRemainingReserve()
    {
        orders["d"] = orders["b"];
        var r = Reconcile([4], [3], []);
        Assert.Equal((4, 9), (r.Current, r.Future));
        Assert.Empty(r.Unresolved);
        Assert.Equal(80, (r.Future * 6) + 8 + 12 + 6);
    }

    [Fact]
    public void CrossSignedOrderLossAndMissingInputs()
    {
        static decimal? Ratio(decimal? margin, decimal? haircut, decimal? loss, decimal? maintenance)
        {
            var denominator = margin - haircut + loss;
            return denominator > 0 ? maintenance / denominator : null;
        }
        Assert.Equal(10m / 87, Ratio(900, 20, -10, 100));
        Assert.Null(Ratio(900, 20, null, 100));
        Assert.Null(Ratio(10, 10, -1, 100));
    }

    [Fact]
    public void ShortExecutionAndKnownBreach()
    {
        static decimal? Bound(decimal? price) => (2 * price) - 205 + ((205 + (2 * price)) * 0.001m) + 1.4m;
        Assert.Equal(20.829m, Bound(112));
        Assert.Null(Bound(null));
        Assert.Equal(56.865m, Bound(130));
        Assert.True(Bound(130) > 50);
    }

    // Целочисленное масштабирование сохраняет точную обратную границу 57/70.
    private static decimal Loss(decimal btc, decimal eth, int scale = 1) =>
        ((2 * ((100 * scale) - btc)) + (3 * (eth - (50 * scale))) +
        Math.Max((95 * scale) - btc, 0) + Math.Max(eth - (55 * scale), 0)) / scale + 3;

    [Fact]
    public void FixedShocks()
    {
        foreach (var (pct, expected) in new[] { (5, 20.5m), (10, 43m), (15, 68m), (30, 143m) })
        {
            Assert.Equal(expected, Loss(100 - pct, 50 + (pct / 2m)));
            foreach (var d in new[] { -pct, pct })
            {
                Assert.Equal(3 - (2 * d) + Math.Max(-d - 5, 0), Loss(100 + d, 50));
                Assert.Equal(3 + (3 * d / 2m) + Math.Max((d / 2m) - 5, 0), Loss(100, 50 + (d / 2m)));
            }
        }
    }

    [Fact]
    public void AdaptiveShocks()
    {
        static double? Shock(double[] values, double? gap)
        {
            if (values.Length < 30 || gap is null)
            {
                return null;
            }

            var mean = values.Average();
            var sigma = Math.Sqrt(values.Sum(x => (x - mean) * (x - mean)) / (values.Length - 1));
            return Math.Max(0.05, Math.Max(3 * sigma, gap.Value));
        }
        var values = Enumerable.Repeat(new[] { 0.04, -0.04, 0 }, 10).SelectMany(x => x).ToArray();
        Assert.Equal(0.12 * Math.Sqrt(20d / 29), Shock(values, 0.06)!.Value, 8);
        Assert.Null(Shock(values[..^1], 0.06));
        Assert.Null(Shock(values, null));
    }

    [Fact]
    public void HistoricalPathWithoutMarketProvenance()
    {
        static decimal? Replay(decimal[] frames, bool verified) => verified && frames.Length > 0 ? frames.Max() : null;
        decimal[] losses = [Loss(100, 50), Loss(95, 55), Loss(90, 60)];
        Assert.Equal(new decimal[] { 3, 28, 63 }, losses);
        Assert.Null(Replay(losses, false));
        Assert.Null(Replay([], false));
    }

    [Fact]
    public void ReverseStressOnOneDeclaredPath()
    {
        foreach (var d in new[] { -7, 0, 7 })
        {
            var numerator = 5700 + d;
            Assert.Equal(Math.Sign(d), Loss(700000 - (10 * numerator), 350000 + (10 * numerator), 7000).CompareTo(50m));
        }
    }
}
