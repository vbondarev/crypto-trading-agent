using Simulator.Application.Studies;
using Xunit;
using static Simulator.Application.Studies.Comparisons;
using static Simulator.Application.Studies.HypothesisCatalog;
using static Simulator.Application.Studies.HypothesisPairs;

namespace Simulator.Core.Tests.Application;

public sealed partial class HypothesisTests
{
    private static PriceStructure.Observation Candle(long time, decimal price, string state = "up")
    {
        var trend = new PriceStructure.Trend(1, 1, state);
        return new(new(time, time + 10, time + 10, price, price, price, price, 1), trend, trend, null, null);
    }

    private static Population BuildPopulation(PriceStructure.Scale[] scales, Anchor[] anchors, Feature[] features,
        NewsAnalysis.Report news, Outcomes.Bounce[]? bounces = null)
    {
        var inventory = scales.ToDictionary(s => s.Name, s =>
            new Inventory([], [], [], s.Name == "H1" ? features : []));
        var study = new Study(null, null, [0, 100, 200, 300, 400, 500], inventory, anchors, []);
        var links = anchors.Select(a => new Outcomes.Link(a.Slice.Scale, a.Slice.Kind, a.Source, a.Time, a.End, [], a.Id)).ToArray();
        var events = new Outcomes.Study(new() { ["H1"] = new([], bounces ?? [], [], [], [], []) }, links, null);
        var settings = Profile();
        settings.Inference.AgeBars = 5;
        settings.Inference.Misses = 1;
        return new(study, new("r", "SOLUSDT", "d", "s", "c", 0, 500, scales, []), events, news,
            settings, TestContext.Current.CancellationToken);
    }

    [Fact]
    public void ClosingsCoverUntouchedVersionsAndContinueAfterLastApproach()
    {
        var zone = new PriceStructure.Zone(1, "exact", false, 100, 100, 0, 10, null, [], 0, 0);
        var blocked = zone with { Version = 2, Rule = "p0", Lower = 99, Upper = 101, Known = 30, Until = 80 };
        var bars = Enumerable.Range(0, 24).Select(i => Candle(i * 10, i == 6 ? 100 : 102)).ToArray();
        var scale = new PriceStructure.Scale("H1", 10, bars, [], [],
            [zone, blocked, zone with { Version = 3, Lower = 90, Upper = 90 }], [], [], null);
        var news = new NewsAnalysis.Report(0, 500, [], [], "");
        var none = BuildPopulation([scale], [], [], news);
        var slice = new Slice("H1", "bounce", true, 1, 1, "BTCUSDT=0/ETHUSDT=1");
        Assert.Null(none.Read(new(slice, Activity, Filters[0])));
        Assert.Equal(2, none.Decisions.Length);
        var first = none.Decisions[0].Closings;
        Assert.Equal(23, first.Sum(x => x.Last - x.First + 1));
        Assert.DoesNotContain(first, r => r.First <= 6 && r.Last >= 6);
        Assert.True(first[0].KeepAge);
        Assert.False(first[^1].KeepAge);
        Assert.Equal(23, first[^1].Last);
        Assert.Equal(0, first.Single(r => r.First <= 2 && r.Last >= 2).Offset);
        Assert.NotEqual(0, first[^1].Offset);

        // Первая реакция в истории, затем два подхода. На первом закрытии нет цены контроля.
        Population StudyWith(bool lastAnswer)
        {
            int[] indexes = [4, 12, 21];
            var contacts = indexes.Select(i => new PriceStructure.Touch(1, i * 10, i * 10 + 10, i * 10,
                0, true, false, false, null, [])).ToArray();
            var starts = indexes.Select((i, id) => new Anchor(id, slice, id, i, i * 10, i * 10, i * 10 + 20,
                i * 10 + 20, id == 2 && lastAnswer, null, null, [])).ToArray();
            var outcomes = indexes.Select((i, id) => new Outcomes.Bounce(id, i, 1, i + 1, 1, 1, 101, null,
                starts[id].Answer, null, "horizon", [])).ToArray();
            return BuildPopulation([scale with { Contacts = contacts }], starts, [], news, outcomes);
        }
        var touched = StudyWith(true);
        var changed = StudyWith(false);
        Assert.Equal(first, touched.Decisions[0].Closings);
        Assert.Equal(none.Decisions[1].Closings, touched.Decisions[1].Closings);
        Assert.Empty(touched.Decisions[1].Rules);
        Assert.Contains(touched.Decisions[0].Rules, r => r.Part == 1 && r.Prior == 1 && r.Matched == 0 &&
            !r.KeepSeries && r.KeepControl == null);
        foreach (var filter in Filters)
        {
            var test = new Test(slice, Activity, filter);
            var series = touched.Read(test)!;
            Assert.Equal(2, series.Total);
            Assert.Equal(series.Pairs.Select(p => p.Variant), changed.Read(test)!.Pairs.Select(p => p.Variant));
            if (filter == "Контроль")
            {
                Assert.Empty(series.Pairs);
                Assert.Contains(series.Evidence!, e => e.Contains("нет пары"));
            }
            else
            {
                Assert.Equal(2, series.Pairs.Length);
                Assert.All(series.Pairs, row => Assert.Equal(0, row.Variant));
            }
        }
    }

    private static NewsAnalysis.Entry PublicationAt(int i, long time, bool asset)
    {
        var key = "cluster" + i;
        var article = new Publication("source", "", "", "", "", time, asset ? "SOLUSDT" : null);
        return new(new(key, time, [new(key, article, time, time, "verified")]),
            new(null, null, [], 2, new(0, 0)), false);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(3, 0)]
    [InlineData(4, 1)]
    [InlineData(5, 51)]
    public void AllSixInteractionModelsUseTheRegisteredFactors(int product, int x0)
    {
        var source = Enumerable.Range(0, 4).ToArray();
        var anchors = source.Select(i =>
        {
            var market = product < 2 && i % 2 == 0 ? "BTCUSDT=-1/ETHUSDT=1" : "BTCUSDT=1/ETHUSDT=1";
            var slice = new Slice("H1", product >= 4 ? "depth" : "exit", true, 4, product == 4 ? i / 2 + 1 : 1, market);
            return Example(i, i is 0 or 3) with { Slice = slice, Time = 20 * i + 10, Decision = 20 * i + 11,
                End = 20 * i + 12, Known = 20 * i + 12, EventKnown = 20 * i + 11 };
        }).ToArray();
        var entries = anchors.Select(a => PublicationAt(a.Id, a.Decision - 1, a.Id >= 2)).ToArray();
        var news = new NewsAnalysis.Report(0, 500, [new("source", "complete", 0, 500)], entries, "");
        var features = source.Select(i =>
        {
            var x = i / 2;
            var z = i % 2;
            var indicators = new ComparisonFeatures.Values(1 + x, 1, 1 + x, null, null, 51 + x, 1, z, null, 1, 1, null);
            return new Feature(i, anchors[i].Decision, indicators, [[z], [z], [z]], [], "0/1", z == 1, z);
        }).ToArray();
        var scales = new[] { "H1", "H4", "D1" }.Select(name => new PriceStructure.Scale(name, 10,
            source.Select(i => Candle(i * 20, 100, name == "H4" && i < 2 ? "down" : "up")).ToArray(),
            [], [], [], [], [], null)).ToArray();
        var test = new Test(anchors[0].Slice, Interaction, Products[product]);
        var data = BuildPopulation(scales, anchors, features, news);
        var rows = data.Variables([.. anchors], test).Values.ToArray();
        Assert.Equal(4, rows.Length);
        Assert.Single(rows.Select(r => r.Stratum).Distinct());
        foreach (var row in rows)
        {
            Assert.Equal(x0 + row.Anchor.Id / 2, row.X);
            Assert.Equal(row.Anchor.Id % 2, row.Z);
            var fit = InteractionFit(rows, row, TestContext.Current.CancellationToken)!.Value;
            Assert.Equal(0.5m, fit.Base, 9);
            Assert.Equal(row.Anchor.Answer, fit.Variant > fit.Base);
        }
        if (product == 2)
        {
            features[0] = features[0] with { Phase = null };
            var missing = BuildPopulation(scales, anchors, features, news);
            Assert.False(missing.Variables([.. anchors], test).ContainsKey(0));
        }
        if (product == 1)
        {
            var gap = BuildPopulation(scales, anchors, features, news with { Coverage = [] });
            Assert.Empty(gap.Variables([.. anchors], test));
            var original = entries[0].Fact;
            entries[0] = entries[0] with { Fact = original with { Versions = [original.Versions[0] with { Available = 11 }] } };
            var late = BuildPopulation(scales, anchors, features, news);
            Assert.False(late.Variables([.. anchors], test).ContainsKey(0));
        }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void EventDiagnosticsReachTheArchivedCard(bool available, bool stable)
    {
        // Четыре строки обучения задают два бинарных признака и XNOR.
        // В проверке ошибка третьей строки меняет знак при исключении одной из первых двух.
        var options = Profile();
        var key = new Slice("H1", "exit", true, 4, 1, "*");
        var test = new Test(key, Interaction, Products[1]);
        var times = new[] { 10L, 30, 50, 70, 120, 140, 160 };
        var starts = times.Select((t, i) =>
        {
            var market = i % 2 == 0 ? "BTCUSDT=-1/ETHUSDT=1" : "BTCUSDT=1/ETHUSDT=1";
            var y = i is 0 or 3 or 4 || i == 6 && !stable;
            return Example(i, y) with { Slice = key with { Market = market }, Time = t, Decision = t + 1,
                End = t + 2, Known = t + 2, EventKnown = t + 1 };
        }).ToArray();
        var features = starts.Select(a => new Feature(a.Id, a.Decision,
            new(null, null, null, null, null, null, null, null, null, null, null, null),
            [[1], [1], [1]], [], null, false, null)).ToArray();
        var inventory = new Inventory([], [], [], features);
        var study = new Study(null, null, [0, 100, 200, 300, 400, 500], new() { ["H1"] = inventory }, starts, []);
        var links = starts.Select(a => new Outcomes.Link("H1", "exit", a.Id, a.Time, a.End, [], a.Id)).ToArray();
        var events = new Outcomes.Study(new() { ["H1"] = new([], [], [], [], [], []) }, links, null);
        var entries = starts.Select(a => PublicationAt(a.Id, a.Time, a.Id % 4 >= 2)).ToArray();
        if (!available)
        {
            entries[4] = entries[4] with { Reaction = entries[4].Reaction with { Placebo = null } };
        }
        var news = new NewsAnalysis.Report(0, 500, [new("source", "complete", 0, 500)], entries, "");
        var scale = new PriceStructure.Scale("H1", 10, [], [], [], [], [], [], null);
        var report = new PriceStructure.Report("r", "SOLUSDT", "d", "s", "c", 0, 500, [scale], []);
        var token = TestContext.Current.CancellationToken;
        var series = new Population(study, report, events, news, options, token).Read(test)!;
        Assert.Equal(3, series.Pairs.Length);
        Assert.Equal(!available, series.Warnings.Length > 0);
        Assert.Equal(!stable, series.Instability.Length > 0);
        var date = DateTimeOffset.UnixEpoch;
        var form = new Simulator.Contracts.Studies.Conditions("SOLUSDT", "LONG", date, date.AddMilliseconds(500),
            50, 500, 5, 50, 10, 10, 20);
        var run = new Simulator.Contracts.Studies.Research("r", form, "v", 0) { DataVersion = "d" };
        var result = HypothesisReport.Evaluate(run, study, report, events, news, options, token);
        var index = Array.IndexOf(Enumerate(form.Symbol, options).ToArray(), test);
        var card = result.Cards[index];
        Assert.Equal(3, card.Matched);
        Assert.Equal(3, card.Evidence.Length);
        Assert.Equal(!available, card.Reasons.Any(r => r.Contains("плацебо")));
        Assert.Equal(!stable, card.Reasons.Any(r => r.Contains("Знак не сохраняется")));
        Assert.Equal(3, card.Outcome); // Нет остальных трёх частей и квалификации.
    }

    [Theory]
    [InlineData(true, true, true, 0)]
    [InlineData(true, true, false, 1)]
    [InlineData(false, true, true, 3)]
    [InlineData(true, false, true, 3)]
    public void MissingNewsControlAndMeasuredSignChangeAreDifferentOutcomes(bool control, bool placebo, bool stable, int expected)
    {
        var entries = Enumerable.Range(0, 3).Select(i => PublicationAt(i, i + 1, false)).ToArray();
        entries[0] = entries[0] with
        {
            Reaction = entries[0].Reaction with { Controls = control ? 2 : 1, Placebo = placebo ? new(0, 0) : null },
        };
        var news = new NewsAnalysis.Report(0, 500, [new("source", "complete", 0, 500)], entries, "");
        var rows = new List<Observation>();
        for (var i = 0; i < entries.Length; i++)
        {
            // При неустойчивости полный выигрыш положителен, без первого кластера отрицателен.
            rows.Add(new(i, 0, 0, i == 0 ? 0.8m : 0.1m, stable ? 0 : 0.2m, "", Cluster: entries[i].Fact.Key));
        }
        var warnings = new HashSet<string>();
        var instability = new HashSet<string>();
        var evidence = new List<string>();
        NewsChecks(news, rows, rows.ToDictionary(r => r.Id, r => r.Id), 2, warnings, evidence, instability);
        Assert.Equal(3, evidence.Count);
        Assert.Equal(!control || !placebo, warnings.Count > 0);
        Assert.Equal(!stable, instability.Count > 0);
        var bounds = new BlockInference.Estimate(4, 12, new(0.015m, 0.025m), null, null);
        Assert.Equal(expected, HypothesisReport.Decide([bounds, bounds, bounds], [1, 1, 1, 1],
            0.01m, warnings.Count != 0, true, instability.Count != 0));
    }
}
