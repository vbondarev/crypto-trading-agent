using Simulator.Application.Storage.CandleHistory;
using Simulator.Application.Studies;
using Simulator.Contracts.Studies;
using Xunit;
using static Simulator.Application.Studies.Comparisons;
using static Simulator.Application.Studies.ComparisonFeatures;
using static Simulator.Application.Studies.PriceStructure;

namespace Simulator.Core.Tests.Application;

public sealed class ComparisonTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static Slice Scope => new("H1", "exit", true, 4, 1, "BTCUSDT=0/ETHUSDT=1");
    private static Anchor Event(int id, long t, bool hit = true) =>
        new(id, Scope, id, id, t, t + 1, t + 2, t + 2, hit, null, null, []);
    private static Bar Flat(int i) => new(i, i + 1, i + 1, 100, 100, 100, 100, null) { Volume = 10 };

    [Fact]
    public void CardIsBoundBeforeDisclosure()
    {
        var date = DateTimeOffset.UnixEpoch;
        var form = new Conditions("ATOMUSDT", "LONG", date, date.AddHours(6), 50, 500, 5, 50, 10, 10, 20);
        var run = new Research("test", form, "v", 0) { DataVersion = "1" };
        var settings = new StructureOptions();
        var pinned = ComparisonPolicy.Pin(run, settings, date);
        Assert.NotNull(ComparisonPolicy.Restriction(pinned, settings));
        settings.Comparison = new() { MinHistory = 5, MinGroups = 3, Coverage = 0.6m, Effect = 0.01m, Evidence = "fixture" };
        var valid = ComparisonPolicy.Pin(run, settings, date);
        Assert.Null(ComparisonPolicy.Restriction(valid, settings));
        var retry = ComparisonPolicy.Pin(valid with { Session = "second" }, settings, date.AddMinutes(2));
        Assert.Same(valid.Comparison, retry.Comparison);
        Assert.Null(ComparisonPolicy.Restriction(retry, settings));
        var late = ComparisonPolicy.Pin(run with { ContextRead = true }, settings, date);
        Assert.NotNull(ComparisonPolicy.Restriction(late with { Session = "second" }, settings));
        settings.Window = 7;
        Assert.NotNull(ComparisonPolicy.Restriction(retry, settings));
    }

    [Fact]
    public void WarmupVolumeAndRelativeChanges()
    {
        var rows = Enumerable.Range(0, 130).Select(Flat).ToArray();
        rows[20] = rows[20] with { Volume = 30 };
        rows[21] = rows[21] with { Volume = 0 };
        var values = ComparisonFeatures.Indicators(rows, 100, Token);
        Assert.Null(values[19].Volume);
        Assert.Equal(3m, values[20].Volume);
        Assert.Equal(0m, values[21].Volume);
        Assert.Equal(0m, values[49].Spread);
        Assert.Equal(50m, values[14].Rsi);
        Assert.Equal(0m, values[13].Relative);
        Assert.Null(values[115].Regime);
        Assert.Null(Ratio(2, 0));
        Assert.Null(ComparisonFeatures.Indicators([.. rows[..30], .. rows[31..]], 100, Token)[30].Rsi);
        Assert.Null(ComparisonFeatures.Indicators(rows.Select(x => x with { Volume = 0 }).ToArray(), 100, Token)[20].Volume);
        rows[10] = rows[10] with { Volume = null };
        Assert.Null(ComparisonFeatures.Indicators(rows, 100, Token)[20].Volume);
        var rising = rows.Select((x, i) => x with { High = 100 + i, Low = 100, Close = 100 + i }).ToArray();
        var measured = ComparisonFeatures.Indicators(rising, 100, Token);
        Assert.Equal(100m, measured[14].Rsi);
        Assert.Equal(950m / 119, measured[19].Fast);
        Assert.Null(measured[112].Regime);
        Assert.Equal(1, measured[113].Regime);
        Assert.Equal(0, Band(1, (1, 2)));
        Assert.Equal(0, Band(2, (1, 2)));
        Assert.Null(Band(1, (1, 1)));
    }

    [Fact]
    public void OutOfSamplePairsAndBoundaries()
    {
        Assert.Equal([0L, 20, 40, 60, 80, 100], ComparisonPolicy.Cuts(0, 100));
        var rows = Enumerable.Range(0, 11).Select(i => Event(i, i * 4, i < 4 || i == 10)).ToList();
        var trials = rows.Select(a => new Trial(a, "EMA", "test", "", 0, a.Id is 0 or 2 or 3 or 7 ? 1 : 0,
            a.Id == 10 ? "missing" : null)).ToList();
        var test = new Trial(Event(11, 81), "EMA", "test", "", 0, 1, null);
        rows.Add(test.Anchor);
        trials.Add(test);
        var boundary = Event(12, 78) with { End = 82, Known = 82 };
        rows.Add(boundary);
        trials.Add(test with { Anchor = boundary });
        var frame = new Frame(rows, 80, 100, Token);
        var sample = frame.Evaluate([.. trials], new(), _ => throw new InvalidOperationException(), Token);
        var pair = Assert.Single(sample.Pairs);
        Assert.Equal(10, pair.Forecast.History);
        Assert.Equal(0.2975m, pair.BaseLoss - pair.Loss);
        Assert.Equal(0.27m, Loss(0.4m, true) - Loss(0.7m, true));
        var replace = trials.Take(10).Select(t => t with { Base = t.Anchor.Id is 0 or 1 or 4 or 5 or 6 ? 0 : 1 }).ToArray();
        Assert.Equal(new Prediction(0.4m, 0.75m, 10, 5, 4), Predict(replace, test, 1));
        Assert.Null(Predict(replace.Select(t => t with { Value = 1 }).ToArray(), test, 1));
        var group = new[] { pair with { BaseLoss = 0.3m, Loss = 0 }, pair with { BaseLoss = 0.1m, Loss = 0 },
            pair with { Group = 99, BaseLoss = 0, Loss = 0.1m } };
        Assert.Equal(0.05m, Mean(group, p => p.BaseLoss - p.Loss));
        Assert.Null(Summarize(4, sample, [11], rows, new()).Gain);
    }

    [Fact]
    public void DelayedBridgeDoesNotRewritePastBlock()
    {
        var anchors = Enumerable.Range(0, 6).Select(i => Event(i, 3 * i)).ToList();
        anchors.Add(Event(6, 21, false) with { Legs = new() { ["basic"] = 44 } });
        anchors.Add(Event(7, 26) with { Legs = new() { ["basic"] = 45 } });
        var policy = new ComparisonPolicy();
        Sample Check()
        {
            var frame = new Frame(anchors, 20, 40, Token);
            return frame.Evaluate(anchors.Select(a => new Trial(a, "test", "variant", "", 0, a.Id % 2, null)).ToArray(),
                policy, _ => throw new InvalidOperationException(), Token);
        }
        var before = Check();
        Assert.Equal(2, before.Pairs.Count);
        anchors.Add(Event(8, 41) with { Legs = new() { ["basic"] = 44, ["atr"] = 45 } });
        Assert.Equal(before.Pairs.ToArray(), Check().Pairs.ToArray());
        anchors[0] = anchors[0] with { Legs = new() { ["basic"] = 44 } };
        var filtered = Check();
        Assert.Equal(7, Assert.Single(filtered.Pairs).Id);
        Assert.Equal(1, filtered.Excluded["Связь с обучением"]);
    }

    [Fact]
    public void OneNegativeSegmentationPreventsNomination()
    {
        var policy = new ComparisonPolicy { Effect = 0.01m };
        var blocks = Enumerable.Range(1, 4).Select(b => new Score(b, 5, 5, 5, 5, 5, 0.5m, 0.45m,
            [], [], new() { ["basic"] = 0.05m, ["atr"] = 0.01m }, 0, null)).ToArray();
        Assert.True(Decide(Scope, "Окно", "3", blocks, null, policy).Candidate);
        blocks[0].Sensitivity["atr"] = -0.01m;
        Assert.False(Decide(Scope, "Окно", "3", blocks, null, policy).Candidate);
    }

    [Fact]
    public void OpenLegAndUnseenContactAreNotCompletedHistory()
    {
        var rows = Enumerable.Range(0, 5).Select(i => Event(i, 3 * i)).ToList();
        rows[0] = rows[0] with { Legs = new() { ["basic"] = 1 } };
        rows[1] = rows[1] with { Legs = new() { ["basic"] = 2 } };
        rows.Add(Event(5, 19) with { Decision = 19, EventKnown = 22, End = 24, Known = 24, Legs = new() { ["basic"] = 2 } });
        rows.Add(Event(6, 25));
        var frame = new Frame(rows, 20, 40, Token, new() { [1] = 21, [2] = 18 });
        var trials = rows.Select(a => new Trial(a, "test", "variant", "", 0, a.Id % 2, null)).ToArray();
        var sample = frame.Evaluate(trials, new(), _ => throw new InvalidOperationException(), Token);
        Assert.Equal(4, Assert.Single(sample.Pairs).Forecast.History);
    }

    [Fact]
    public void EventsUseOriginalClockAndFixedContactTarget()
    {
        var unit = Interval("H1");
        var settings = new StructureOptions
        {
            Window = 5, Period = 14, Multiplier = 1, Scales = ["H1"], Depths = [0.5m],
            Horizons = [4], BounceDistances = [0.5m], Continuations = [1], Costs = [new(1, 1)],
            Reversals = [0.5m, 1, 2, 3, 5], PercentZones = [0.5m, 1], AtrZones = [0.25m, 0.5m],
        };
        settings.Comparison.Schedule = [new("TEST", 0, 500 * unit, 480, 0, "fixture")];
        var prices = new decimal[] { 105, 107, 110, 108, 107.8m, 104, 100, 103, 105, 108, 111, 109, 106, 103, 100.5m, 104 };
        var raw = Enumerable.Range(0, 128).Select(i =>
        {
            var price = prices[i % prices.Length];
            return new Minute("TEST", i * unit, (i + 1) * unit, (i + 1) * unit, price, price + 0.1m,
                price - 0.1m, price, 10, "synthetic");
        }).ToArray();
        var end = 129 * unit;
        var bars = new List<Bar>();
        var scale = Calculate("H1", raw, 0, end, settings, 0, Token, bars.Add);
        var outcomes = Outcomes.Evaluate(scale, settings, null, Token);
        var anchors = new List<Anchor>();
        var trials = new List<Trial>();
        var input = new Input(bars, new() { ["BTCUSDT"] = Market(bars, 3), ["ETHUSDT"] = Market(bars, 3) });
        var inventory = Collect("TEST", scale, outcomes, input, settings, 0, end, null, anchors, trials, Token);
        Assert.Equal(0, inventory.Windows[1].DifferentStarts);
        Assert.True(inventory.Windows[0].DifferentStarts > 0);
        Assert.Contains(inventory.Features, f => f.Phase != null);
        Assert.Contains(trials, t => t.Family == "Объём" && t.Value == 1 && t.Missing == null);
        Assert.Contains(anchors, a => a.Slice.Kind == "bounce");
        foreach (var a in anchors)
        {
            var feature = inventory.Features[a.Id];
            var variants = trials.Where(t => t.Anchor.Id == a.Id).ToArray();
            Assert.Equal(5, variants.Count(t => t.Family == Turn));
            if (a.Slice.Kind == "depth")
            {
                var point = scale.Points[outcomes.Depths[a.Source].Pivot];
                Assert.Equal(point.Known == a.Decision, feature.Confirmation);
            }
            if (a.Slice.Kind == "bounce")
            {
                Assert.Equal(a.Time, a.Decision);
                Assert.True(a.EventKnown > a.Decision);
                Assert.Equal(4, variants.Count(t => t.Family == "Зона"));
                Assert.Equal(outcomes.Bounces[a.Source].Reaction, a.Answer);
            }
            foreach (var leg in a.Legs.Values.Select(i => scale.Legs[i]))
            {
                Assert.True(leg.Start <= a.Time && a.Time < leg.End);
            }
        }
        var early = trials.Where(t => t.Family == Turn && t.Anchor.Decision < 85 * unit).Select(t => t.Value).ToArray();
        raw[100] = raw[100] with { High = 300, Close = 300 };
        bars.Clear();
        var changed = Calculate("H1", raw, 0, end, settings, 0, Token, bars.Add);
        var later = new List<Trial>();
        Collect("TEST", changed, Outcomes.Evaluate(changed, settings, null, Token), input, settings, 0, end, null, [], later, Token);
        Assert.NotEmpty(early);
        Assert.Equal(early, later.Where(t => t.Family == Turn && t.Anchor.Decision < 85 * unit).Select(t => t.Value).ToArray());
    }

    [Fact]
    public void ContinuousAndOrdinalModelsShareHistory()
    {
        var sample = Enumerable.Range(0, 12).Select(i => new Trial(Event(i, i * 5, i % 2 == 0),
            "ATR", "ATR", "", i % 3 + 1, i % 3 - 1, null, Logistic: true)).ToArray();
        var predicted = Predict(sample, sample[0], 5);
        Assert.Equal(new Prediction(0.5m, 0.5m, 12, 12, 12), predicted);
        Assert.Null(Predict(sample.Select(t => t with { Base = 1 }).ToArray(), sample[0], 5));
    }

    [Fact]
    public void RanksDoNotFollowLateWinner()
    {
        var early = new[] { 0.03m, 0.02m, 0.02m, 0.01m, -0.01m };
        var late = new[] { -0.01m, 0.02m, 0.03m, 0m, 0.04m };
        var grid = new[] { "0.5", "1", "2", "3", "5" };
        Row Example(int i) => new(Scope, Turn, grid[i], Enumerable.Range(1, 4).Select(b =>
            new Score(b, 5, 5, 5, 5, 5, 0.5m, 0.5m - (b == 4 ? late[i] : early[i]), [], [], [], 0, null)).ToArray(), false, null);
        var rows = Enumerable.Range(0, 5).Select(Example).ToArray();
        var result = Rank(rows, null, 0.01m);
        Assert.Equal(new int?[] { 1, 2, 2, 3, 4 }, result.Select(r => r.Rank));
        Assert.Equal([1m, 2m], result[1].Range!);
        Assert.Equal(2, result.Count(r => r.Range != null));
        rows[0].Blocks[3] = rows[0].Blocks[3] with { Loss = 0.1m };
        Assert.Equal(result.Select(r => r.Rank), Rank(rows, null, 0.01m).Select(r => r.Rank));
        Assert.All(Rank(rows.Select(r => r with { Slice = Scope with { Market = "?" } }).ToArray(), null, 0.01m),
            r => Assert.Null(r.Rank));
        Assert.All(Rank(rows, "late", 0.01m), r => Assert.Null(r.Rank));
        rows[0] = Example(0);
        rows[2].Blocks[0] = rows[2].Blocks[0] with { Reason = "missing" };
        Assert.All(Rank(rows, null, 0.01m), r => Assert.Null(r.Range));
        Assert.Null(Rank(rows, null, 0.01m)[2].Rank);
    }
}
