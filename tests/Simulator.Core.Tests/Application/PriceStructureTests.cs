using Simulator.Application.Storage.CandleHistory;
using Simulator.Application.Studies;
using Xunit;
using static Simulator.Application.Studies.PriceStructure;

namespace Simulator.Core.Tests.Application;

public sealed class PriceStructureTests
{
    private static StructureOptions Settings(int window = 3) => new()
    {
        Window = window, Period = 2, Multiplier = 1, Scales = ["D1", "H4", "H1", "M15"],
        Depths = [0.5m, 1, 2, 3, 5], Horizons = [4, 12, 24], BounceDistances = [0.5m, 1],
        Continuations = [0.5m, 1], Costs = [new(1, 1), new(2, 1), new(1, 2)], Reversals = [0.5m, 1, 2, 3, 5], PercentZones = [0.5m, 1], AtrZones = [0.25m, 0.5m],
    };

    private static Minute[] Bars(string name, params decimal[] prices) =>
        prices.Select((p, i) => new Minute("TEST", i * Interval(name), (i + 1) * Interval(name),
            (i + 1) * Interval(name), p, p + 1, p - 1, p, 1, "test")).ToArray();

    private static Scale Run(Minute[] rows, string name = "H1", StructureOptions? settings = null) =>
        Calculate(name, rows, 0, rows[^1].Closed + 1, settings ?? Settings(), 0, TestContext.Current.CancellationToken);

    [Theory]
    [InlineData(3, 1)]
    [InlineData(5, 2)]
    [InlineData(7, 3)]
    public void ConfirmationNeedsRightHandBars(int window, int delay)
    {
        var rows = Bars("H1", 10, 11, 12, 15, 12, 11, 10);
        var point = Assert.Single(Run(rows, settings: Settings(window)).Points);
        Assert.Equal(rows[3 + delay].Closed, point.Known);
        Assert.Empty(Run(rows[..(3 + delay)], settings: Settings(window)).Points);
        rows[4] = rows[4] with { High = 16 };
        Assert.Empty(Run(rows, settings: Settings(window)).Points);
        rows[4] = rows[4] with { High = 13 };
        rows[3] = rows[3] with { Low = 4 };
        var dual = Run(rows, settings: Settings(window));
        Assert.Equal(2, dual.Points.Length);
        Assert.DoesNotContain(dual.Legs, x => x.Rule == "basic");
        Assert.Empty(Run(rows.Where((_, i) => i != 3).ToArray()).Points);
    }

    [Theory]
    [InlineData("D1")]
    [InlineData("H4")]
    [InlineData("H1")]
    [InlineData("M15")]
    public void TrendsUseBothPairs(string name)
    {
        foreach (var (prices, expected) in new (decimal[], string)[]
        {
            ([12, 20, 10, 25, 12, 22], "Рост"), ([12, 25, 10, 20, 8, 15], "Снижение"),
            ([12, 20, 10, 25, 8, 15], "Смешанное"), ([12, 20, 10, 20, 8, 15], "Равенство"),
        })
        {
            var result = Run(Bars(name, prices), name);
            Assert.Equal("Недостаточно истории", result.Samples[0].Basic.State);
            Assert.Equal(expected, result.Samples[^1].Basic.State);
            Assert.Equal(expected, result.Samples[^1].Filtered.State);
        }
    }

    [Fact]
    public void ReversalUsesRunningCloseAndInclusiveThreshold()
    {
        var scale = Run(Bars("H1", 100, 120, 118.8m));
        Assert.Equal(2, scale.Legs.Count(l => l.Complete));
        Assert.Equal(["r0", "r1"], scale.Legs.Where(l => l.Direction == -1).Select(l => l.Rule));
        var leg = Assert.Single(scale.Legs, l => l.Rule == "r1" && l.Complete);
        Assert.Equal(20m, leg.Amplitude);
        Assert.Equal(20m, leg.Percent);
        Assert.Equal(3600000, leg.Duration);
        Assert.Equal(leg.End, scale.Legs.Single(l => l.Rule == "r1" && !l.Complete).Start);
        Assert.Empty(Run(Bars("H1", 100, 100.1m)).Legs);
        var mirror = Run(Bars("H1", 100, 90, 80, 80.8m));
        Assert.Equal(2, mirror.Legs.Count(l => l.Direction == 1));
    }

    [Fact]
    public void WilderAndCutoff()
    {
        var rows = Bars("H4", 10, 13, 11, 20);
        var scale = Calculate("H4", rows, 0, rows[^1].Closed, Settings(), 0, TestContext.Current.CancellationToken);
        Assert.Equal([null, 3m, 3m], scale.Samples.Select(x => x.Bar.Atr));
        Assert.Equal(scale.Samples, Run(rows[..3], "H4").Samples);
        Assert.Equal(scale.Points, Run(rows, "H4").Points.Take(scale.Points.Length));
    }

    [Fact]
    public void ContactsCountOnlyPastReturns()
    {
        var rows = Bars("H1", 105, 101, 102, 100.5m, 100.5m, 102, 100.5m);
        rows[3] = rows[3] with { Low = 100, Close = 100, Open = 102 };
        rows[4] = rows[4] with { Low = 100, Close = 100 };
        var scale = Run(rows);
        var id = scale.Zones.First(z => !z.Top && z.Rule == "exact").Version;
        Assert.Equal([0, 1], scale.Contacts.Where(t => t.Version == id).Select(t => t.Prior));
    }

    [Theory]
    [InlineData(0.5, 1)]
    [InlineData(1, 2)]
    [InlineData(1.5, 3)]
    [InlineData(2, 4)]
    public void PivotVolatilityIsFrozen(decimal multiplier, decimal threshold)
    {
        var swing = new Swing("atr", multiplier);
        swing.Accept(new(0, 1, 100, false, 2));
        swing.Accept(new(1, 2, 100 + threshold - 0.01m, true, 0.1m));
        swing.Accept(new(2, 3, 100 + threshold, true, 99));
        swing.Accept(new(3, 4, 100 + threshold, true, 1));
        swing.Finish(5, false);
        var leg = Assert.Single(swing.Legs);
        Assert.Equal(3, leg.Start);
        Assert.Equal(2, leg.To.Time);
        Assert.Equal(threshold, leg.Distance);
        Assert.False(leg.Complete);
    }

    [Theory]
    [InlineData(2, 2, 1)]
    [InlineData(1, 3, 2)]
    public void CompleteSpanAndIndependentZoneFamilies(decimal atr, int small, int large)
    {
        var levels = new Levels(Settings());
        levels.Add(new(0, 1, 100.8m, false, 2), atr);
        levels.Add(new(1, 2, 100, false, 2), atr);
        levels.Add(new(2, 3, 100.4m, false, 2), atr);
        levels.Add(new(3, 4, 100, true, 2), atr);
        var active = levels.History(0).Where(z => z.Until == null && !z.Top).ToArray();
        Assert.Equal(3, active.Count(z => z.Rule == "exact"));
        Assert.Equal(2, active.Count(z => z.Rule == "p0"));
        Assert.Equal(100.4m, active.Single(z => z.Rule == "p0" && z.Lower == 100).Upper);
        Assert.Equal(100.8m, active.Single(z => z.Rule == "p1").Upper);
        Assert.Equal(small, active.Count(z => z.Rule == "a0"));
        Assert.Equal(large, active.Count(z => z.Rule == "a1"));
        var equality = new Levels(Settings());
        equality.Add(new(0, 1, 100, true, null), null);
        equality.Add(new(1, 2, 100.5m, true, null), null);
        Assert.Single(equality.History(0), z => z.Until == null && z.Rule == "p0");
        Assert.DoesNotContain(equality.History(0), z => z.Rule.StartsWith('a'));
    }

    [Theory]
    [InlineData(102, 1)]
    [InlineData(99, 0)]
    public void OnlyFirstReturnBeyondTheApproachBoundaryCounts(decimal exit, int expected)
    {
        var levels = new Levels(Settings());
        levels.Add(new(0, 1, 100, false, 2), 2);
        levels.Add(new(1, 2, 101, false, 2), 2);
        var id = levels.History(0).Single(z => z.Rule == "p1" && z.Until == null).Version;
        var token = TestContext.Current.CancellationToken;
        levels.Observe(new(2, 3, 3, 102, 102, 100, 101, 2), 102, 102, token);
        levels.Observe(new(3, 4, 4, 101, 101, 100, 100, 2), 101, 101, token);
        levels.Observe(new(4, 5, 5, 100, 102, 99, exit, 2), 100, 100, token);
        levels.Observe(new(5, 6, 6, exit, 102, 99, 101, 2), exit, exit, token);
        Assert.Equal([0, expected], levels.Contacts(0, []).Where(t => t.Version == id).Select(t => t.Prior));
    }

    [Fact]
    public void InvalidConfigurationAndLateRevisions()
    {
        var options = Settings(4);
        Assert.False(options.Valid);
        options.Window = 5;
        options.Period = 0;
        Assert.False(options.Valid);
        options.Period = 14;
        options.AtrZones = [-1];
        Assert.False(options.Valid);
        var rows = Bars("H4", 100, 103, 101, 102);
        rows[1] = rows[1] with { Available = rows[^1].Closed + 1 };
        Assert.Empty(Run(rows, "H4").Points);
    }

    [Fact]
    public void ResolvingCandleCannotAlsoStartAnotherApproach()
    {
        var levels = new Levels(Settings());
        levels.Add(new(0, 1, 100, false, 2), 2);
        levels.Add(new(1, 2, 101, false, 2), 2);
        var id = levels.History(0).Single(z => z.Rule == "p1" && z.Until == null).Version;
        var token = TestContext.Current.CancellationToken;
        levels.Observe(new(2, 3, 3, 102, 103, 99, 102, 2), 102, 102, token);
        levels.Observe(new(3, 4, 4, 102, 103, 100, 102, 2), 102, 102, token);
        var first = Assert.Single(levels.Contacts(0, []), t => t.Version == id);
        Assert.Equal(0, first.Prior);
        Assert.Equal(4, first.Returned);
        levels.Observe(new(4, 5, 5, 102, 103, 100, 102, 2), 102, 102, token);
        var pivot = new Pivot(1, 1, 100, false, null);
        var contacts = levels.Contacts(0, [new(7, "basic", 1, pivot, pivot, 2, 5, true, null, false)]);
        Assert.Equal([0, 1], contacts.Where(t => t.Version == id).Select(t => t.Prior));
        Assert.True(contacts.Select(t => t.Version).Distinct().Count() >= 2);
        Assert.All(contacts, t => Assert.Equal(7, Assert.Single(t.Impulses)));
    }

    [Fact]
    public void ThreeMethodsShareOnePriceSeriesButDifferentTurningPoints()
    {
        var series = Run(Bars("H1", 12, 20, 10, 25, 12, 22));
        foreach (var name in new[] { "basic", "atr", "r0" })
        {
            var leg = series.Legs.First(l => l.Rule == name && l.Direction == -1);
            Assert.Equal(3600000, leg.Duration);
            Assert.Equal(name == "r0" ? 10 : 9, leg.To.Price);
            Assert.Equal(name == "r0" ? 20 : 21, leg.From.Price);
            Assert.Equal(name == "r0" ? 10 : 12, leg.Amplitude);
            Assert.True(leg.Complete);
            Assert.False(series.Legs.Last(l => l.Rule == name).Complete);
        }
    }

    [Fact]
    public void CommonClockDoesNotConfuseMethodsAndScales()
    {
        var day = Run(Bars("D1", 12, 20, 10, 25, 12, 22), "D1");
        var hour = Run(Bars("H1", 12, 25, 10, 20, 8, 15));
        var last = hour.Samples[^1];
        var shifted = last with { Bar = last.Bar with { Known = day.Samples[^1].Bar.Known + Interval("H1") },
            Basic = day.Samples[^1].Basic, Agree = false };
        hour = hour with { Samples = [.. hour.Samples, shifted] };
        var times = Compare([day, hour]);
        Assert.False(times[^2].BasicAgreement);
        Assert.True(times[^1].BasicAgreement);
        Assert.False(times[^1].FilteredAgreement);
        Assert.Null(Compare([hour])[^1].BasicAgreement);
        Assert.Equal([5, 5], times[^2].SampleIndexes);
    }

    [Fact]
    public void OnlyOverlappingIntervalsConnect()
    {
        var p = new Pivot(0, 0, 100, true, null);
        Leg Create(int i, int from, int to) => new(i, "basic", 1, p, p, from, to, true, null, false);
        var result = Group([Create(0, 0, 60), Create(1, 45, 75), Create(2, 60, 120), Create(3, 120, 180)]);
        Assert.Equal([1, 1, 1, 2], result.Values);
    }
}
