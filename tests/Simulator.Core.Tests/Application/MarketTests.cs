using System.Text.Json;
using Simulator.Application.Storage;
using Simulator.Application.Studies;
using Xunit;

namespace Simulator.Core.Tests.Application;

using History = Simulator.Application.Storage.History;
using Research = Simulator.Application.Studies.Research;

public sealed class MarketTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory().FullName;
    private const long Hour = MarketInput.Hour;

    [Fact]
    public void InputBoundariesAndImmutableRevisions()
    {
        var store = new ResearchStore(root);
        var history = new History(store);
        var bar = new Minute("SOLUSDT", 0, Hour, Hour, 1, 2, 1, 1, 0, MarketInput.HourSource);
        Assert.Null(MarketInput.Check(bar, bar.Symbol, Hour, 60));
        Assert.NotNull(MarketInput.Check(bar, bar.Symbol, Hour - 1, 60));
        Assert.NotNull(MarketInput.Check(bar with { Volume = null }, bar.Symbol, Hour, 60));
        store.PinHours("test", bar.Symbol, 0, [bar]);
        store.PinHours("test", bar.Symbol, 0, []);
        Assert.Equal(bar, Assert.Single(store.Earlier("test", bar.Symbol)));
        var rows = Enumerable.Range(60, 61).Select(i => bar with
        {
            Opened = i * 60000L, Closed = (i + 1) * 60000L, Available = 3 * Hour, Source = ResearchContract.Source,
        }).ToArray();
        history.Import(rows.Select(x => JsonSerializer.Serialize(x)));
        var conditions = new Conditions(bar.Symbol, "LONG", DateTimeOffset.UnixEpoch.AddHours(1),
            DateTimeOffset.UnixEpoch.AddHours(2), 50, 500, 5, 50, 10, 10, 20);
        var run = new Research("test", conditions, "v", 1) { DataVersion = history.Revision() + "-pin" };
        history.Import([JsonSerializer.Serialize(rows[0] with { Close = 2 })]);
        var input = MarketInput.Read(history, run, bar.Symbol, [bar], false, TestContext.Current.CancellationToken);
        Assert.Equal(2, input.Hours.Length);
        Assert.Equal(2 * Hour, input.Graph.Last().Closed);
        Assert.Equal(1m, input.Graph.First().Close);
    }

    [Fact]
    public void EpisodesUsePastOnlyAndNeverUseTheOutcomeToChooseTheCase()
    {
        var report = Calculate(4);
        var map = report.Horizons[0];
        var cell = map.Cells[0];
        Assert.Equal(9, map.Cells.Length);
        Assert.Equal(1, cell.Count);
        Assert.Equal(10m, cell.Median);
        Assert.Equal(4, cell.Analogs.Up);
        Assert.Equal(2, cell.Analogs.Down);
        Assert.Equal("рост", cell.Analogs.Hypothesis);
        Assert.Equal(2, cell.Analogs.Examples.Length);
        Assert.All(cell.Analogs.Examples, example => Assert.Equal(0m, example.Points[1].Percent));
        Assert.Equal(Enumerable.Range(1, 6).Select(i => i * 240 * Hour), cell.Analogs.Times);
        var balanced = Calculate(3).Horizons[0].Cells[0].Analogs;
        Assert.Equal(cell.Analogs.Times, balanced.Times);
        Assert.Null(balanced.Hypothesis);
        Assert.Null(balanced.Limit);
        Assert.Empty(balanced.Examples);
        Assert.NotNull(Calculate(4, late: true).Horizons[0].Cells[0].Analogs.Limit);
        Assert.Equal(1, map.Cells[4].Count);
        Assert.Null(map.Cells[1].Median);
        Assert.Equal(100m, map.Matches[0].Observed);
        Assert.Equal(0m, report.Chart[0].Points[0].Percent);
        Assert.Equal(10m, report.Chart[0].Points[1].Percent);
        Assert.Equal(0m, report.Chart[0].Points[^1].Percent);
        Assert.Equal(new[] { 1, 4, 24 }, report.Horizons.Select(x => x.Hours));
    }

    [Fact]
    public void InterpolationAndNoSelfComparison()
    {
        Assert.Equal(1.75m, MarketAnalysis.Quantile([1, 2, 4, 6], 0.25m));
        Assert.Equal(3m, MarketAnalysis.Quantile([1, 2, 4, 6], 0.5m));
        var report = Calculate(4, symbol: "ETHUSDT");
        Assert.Equal(2, report.Chart.Length);
        Assert.Equal("BTCUSDT", Assert.Single(report.Horizons[0].Matches).Symbol);
    }

    private static MarketAnalysis.Report Calculate(int positive, bool late = false, string symbol = "SOLUSDT")
    {
        var start = DateTimeOffset.UnixEpoch.AddHours(1679);
        var run = new Research("test", new(symbol, "LONG", start, start.AddHours(48), 50, 500, 5, 50, 10, 10, 20),
            "v", 1) { DataVersion = "1" };
        MarketInput Series(string name)
        {
            var bars = Enumerable.Range(1, 1727).Select(i =>
            {
                var price = i % 240 == 0 ? 110 : i > 1 && i % 240 == 1 && (i / 240 <= positive || i == 1681) ? 111 : 100;
                return new Minute(name, (i - 1) * Hour, i * Hour, (late ? 1800 : i) * Hour,
                    100, price, 100, price, 1, MarketInput.HourSource);
            }).ToArray();
            return new(name, bars, [bars[1678], bars[1679], bars[^1]], "h", false);
        }
        return MarketAnalysis.Calculate(run, run.Instruments().Select(Series).ToArray(), TestContext.Current.CancellationToken);
    }

    [Fact]
    public void SnapshotIsBoundToOwnerGenerationAndAcceptedVersion()
    {
        var store = new ResearchStore(root);
        var report = Calculate(4);
        var run = store.Create("key", JsonSerializer.SerializeToElement(new { }), report.Conditions,
            () => "v", owner: "owner", profile: Guid.NewGuid()).Run!;
        run = store.Change(run, run with { DataVersion = "1", Sequence = 1, ContextRead = true, Session = "session" })!;
        report = report with { Run = run.Id };
        var json = JsonSerializer.Serialize(report, ResearchStore.Json);
        store.SaveCalculation(run.Id, json);
        var digest = ResearchStore.Hash(json);
        Assert.False(store.AcceptMarket(run, "wrong", report));
        Assert.False(store.AcceptMarket(run with { Generation = 2 }, digest, report));
        Assert.False(store.AcceptMarket(run, digest, report with { Version = "2" }));
        Assert.True(store.AcceptMarket(run, digest, report));
        Assert.False(store.AcceptMarket(run, digest, report));
        Assert.Null(store.Snapshot(run.Id, "owner"));
        var accepted = store.Read(run.Id)!;
        store.Change(accepted, (accepted with { Probe = false }).Finish(ResearchStatus.MarketReady));
        var restarted = new ResearchStore(root);
        Assert.Null(restarted.Snapshot(run.Id, "other"));
        Assert.Empty(restarted.Archive("other"));
        Assert.Equal(run.Id, Assert.Single(restarted.Archive("owner")).Id);
        restarted.SaveCalculation(run.Id, "{}");
        Assert.Equal(json, restarted.Snapshot(run.Id, "owner"));
    }

    [Fact]
    public void ConfirmationAloneCannotFinishMarket()
    {
        var report = Calculate(4);
        var choices = report.Horizons.SelectMany(h => h.Cells).ToDictionary(c => c.Key, MarketInterpretation.Verdict);
        var run = new Research("test", report.Conditions, "v", 1) { Sequence = 1 };
        Assert.Equal(ResearchStatus.Error, ResearchTransitions.Transition(run, new(CoordinatorStatus.Done)).State);
        var finished = ResearchTransitions.Transition(run with { Sequence = 2, MarketDigest = "pin" }, new(CoordinatorStatus.Done));
        Assert.False(finished.Active);
        Assert.False(finished.Probe);
        Assert.Equal(ResearchStatus.MarketReady, finished.State);
        Assert.Equal(0, finished.Stage);
        var accepted = MarketInterpretation.Apply(report, choices)!;
        Assert.All(accepted.Horizons.SelectMany(h => h.Cells), c => Assert.False(string.IsNullOrEmpty(c.Explanation)));
        choices["1-0"] = "down";
        Assert.Null(MarketInterpretation.Apply(report, choices));
        choices.Remove("1-0");
        Assert.Null(MarketInterpretation.Apply(report, choices));
    }

    [Fact]
    public void NineIndependentPairsWithBoundaryEqualityAndNoLongWindows()
    {
        var start = DateTimeOffset.UnixEpoch.AddHours(200);
        var run = new Research("grid", new("SOLUSDT", "LONG", start, start.AddHours(9), 50, 500, 5, 50, 10, 10, 20),
            "v", 1) { DataVersion = "1" };
        MarketInput Series(string name)
        {
            decimal price = 100;
            var bars = Enumerable.Range(1, 209).Select(i =>
            {
                var j = i - 201;
                var old = price;
                if (j >= 0)
                {
                    price += name switch { "BTCUSDT" => 1 - j / 3, "ETHUSDT" => 1 - j % 3, _ => 0 };
                }
                return new Minute(name, (i - 1) * Hour, i * Hour, i * Hour,
                    old, Math.Max(price, old), Math.Min(price, old), price, 0, MarketInput.HourSource);
            }).ToArray();
            return new(name, bars, [bars[200], bars[^1]], "h", false);
        }
        var report = MarketAnalysis.Calculate(run, run.Instruments().Select(Series).ToArray(), TestContext.Current.CancellationToken);
        var map = report.Horizons[0];
        Assert.Equal(9, map.Observations);
        Assert.All(map.Cells, c =>
        {
            Assert.Equal(1, c.Count);
            Assert.Equal(11.11m, c.Share);
            Assert.Equal(0m, c.Median);
            Assert.Equal(0m, c.Q1);
            Assert.Equal(0m, c.Q3);
        });
        Assert.All(map.Matches, c =>
        {
            Assert.Equal(33.33m, c.Observed);
            Assert.Equal(33.33m, c.Independent);
        });
        Assert.True(report.Horizons[1].Observations > 0);
        Assert.Equal(0, report.Horizons[2].Observations);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(30)]
    [InlineData(59)]
    public void MinuteEdgesPreserveWarmupAndExactContext(int offset)
    {
        var token = TestContext.Current.CancellationToken;
        var start = new DateTimeOffset(2024, 3, 31, 10, offset, 0, TimeSpan.FromHours(3));
        var t = start.ToUnixTimeMilliseconds();
        var floor = t - offset * 60000L;
        var conditions = new Conditions("SOLUSDT", "LONG", start, start.AddHours(48), 50, 500, 5, 50, 10, 10, 20);
        var store = new ResearchStore(root);
        var history = new History(store);
        var run = new Research("edges", conditions, "v", 1);
        var edges = MarketInput.Edges(start);
        Assert.Empty(MarketInput.Edges(start.AddMinutes(-offset)));
        Assert.Equal((floor, t), edges[0]);
        Assert.Equal(start.AddDays(-7).ToUnixTimeMilliseconds() - 60000, edges[1].From);
        Assert.Equal(start.AddMonths(-1).ToUnixTimeMilliseconds() - 60000, edges[2].From);
        foreach (var symbol in run.Instruments())
        {
            Minute M(long time, decimal price) => new(symbol, time, time + 60000, time + 60000,
                price, price, price, price, 1, ResearchContract.Source);
            history.Import(Enumerable.Range(0, 2881).Select(i => JsonSerializer.Serialize(M(t + i * 60000L, 200 + i))));
            store.PinHours(run.Id, symbol, floor - 800 * Hour, Enumerable.Range(0, 800).Select(i =>
            {
                var open = floor - (800 - i) * Hour;
                return new Minute(symbol, open, open + Hour, open + Hour, 100, 100, 100, 100, 60, MarketInput.HourSource);
            }).ToArray());
            for (var i = 0; i < edges.Length; i++)
            {
                var (a, b) = edges[i];
                store.PinHours(run.Id, symbol, -1L - i, Enumerable.Range(0, (int)((b - a) / 60000))
                    .Select(j => M(a + j * 60000L, i == 0 ? 120 : i == 1 ? 100 : 80)).ToArray());
            }
        }
        run = run with { DataVersion = history.Revision() + "-pin" };
        MarketInput Read(string symbol, Research study, long? missing) =>
            MarketInput.Read(history, study, symbol, store.Earlier(run.Id, symbol)
                .Where(b => b.Source == MarketInput.HourSource || b.Opened != missing).ToList(),
                missing.HasValue, token);
        MarketAnalysis.Report Report(long? gap) =>
            MarketAnalysis.Calculate(run, run.Instruments().Select(s => Read(s, run, gap)).ToArray(), token);
        var full = Report(null);
        Assert.Equal(new[] { 47, 44, 24 }, full.Horizons.Select(h => h.Observations));
        Assert.All(full.Chart, s =>
        {
            Assert.Equal(20m, s.Week);
            Assert.Equal(50m, s.Month);
            Assert.Equal(t + 60000, s.Points[0].Time);
            Assert.Equal(0m, s.Points[0].Percent);
            Assert.Equal(t + 48 * Hour, s.Points[^1].Time);
        });
        var boundary = Read(conditions.Symbol, run, null).Hours[800];
        Assert.Equal(60m, boundary.Volume);
        Assert.Equal(120m, boundary.Open);
        Assert.Equal(259m - offset, boundary.Close);
        Assert.Equal(floor + Hour, boundary.Available);
        Assert.All(Report(floor).Horizons, h => Assert.Equal(0, h.Observations));
        var weekGap = Report(edges[1].From).Chart[0];
        Assert.Null(weekGap.Week);
        Assert.Equal(50m, weekGap.Month);
        var monthGap = Report(edges[2].From).Chart[0];
        Assert.Equal(20m, monthGap.Week);
        Assert.Null(monthGap.Month);
        var shortRun = run with { Conditions = conditions with { End = start.AddMinutes(1) } };
        var single = Read(conditions.Symbol, shortRun, null);
        Assert.Single(single.Graph);
        Assert.True(single.Hours[^1].Closed <= t + 60000);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(root, true);
    }
}
