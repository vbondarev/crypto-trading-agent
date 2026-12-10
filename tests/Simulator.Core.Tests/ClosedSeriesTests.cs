using System.Text.Json;
using Simulator.Core;
using Xunit;

namespace Simulator.Core.Tests;

public sealed class ClosedSeriesTests
{
    private const long Minute = PreparedReplay.MinuteMs;
    private static string Small(string file) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "S02.08", file);
    private static string? Archive => Environment.GetEnvironmentVariable("SIMULATOR_SERIES_ARCHIVE");
    public static bool HasArchive => !string.IsNullOrWhiteSpace(Archive);

    public static TheoryData<string> Cases()
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Small("small.json")));
        var cases = new TheoryData<string>();
        foreach (var row in doc.RootElement.EnumerateArray())
            cases.Add(row.GetProperty("name").GetString()!);
        return cases;
    }

    [Fact]
    public void SyntheticInputsMatchManifest() => VerifyManifest(Small, ["small.json", "aggregate.json"]);

    [Theory]
    [MemberData(nameof(Cases))]
    public void SyntheticSeriesAndPointReadsMatchPython(string name)
    {
        var (fixture, expected) = Case(name);
        ClosedSeriesComparison.Verify(fixture, expected, fixture.Evaluate());
    }

    [Fact]
    public void AggregationSkipsIrregularBucketsAndKeepsCompensatedVolume()
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Small("aggregate.json")));
        var rows = doc.RootElement.GetProperty("rows").Deserialize<HistoryBar[]>(ClosedSeriesFixture.Json)!;
        var expected = doc.RootElement.GetProperty("expected").Deserialize<HistoryBar[]>(ClosedSeriesFixture.Json)!;
        Assert.Equal(expected, ClosedSeries.Aggregate(rows, 6, 2));
        Assert.Equal(10000000000000002d, Assert.Single(expected).Volume);
        Assert.Throws<InvalidDataException>(() => ClosedSeries.Aggregate([rows[0], rows[0]], 6, 2));
        Assert.Throws<InvalidDataException>(() => ClosedSeries.Aggregate([rows[1], rows[0]], 6, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => ClosedSeries.Aggregate(rows, 3, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => ClosedSeries.Aggregate(rows, 6, 0));
    }

    [Fact]
    public void ClosedSeriesRejectsInconsistentWarmupAndFormingMode()
    {
        var (fixture, _) = Case("warm-overlap-and-future");
        var rows = fixture.Rows;
        var overlap = fixture.Warm[2][^2];
        var makeGap = fixture.Warm[2].Where(bar => bar.Prices.StartMs != rows[0].Prices.StartMs - 2 * Minute).ToArray();
        Assert.Throws<InvalidDataException>(() => new ClosedSeries(rows, new Dictionary<int, HistoryBar[]>() { [2] = makeGap }).GetCandles(2));
        Assert.Throws<InvalidDataException>(() =>
            new ClosedSeries(rows, new Dictionary<int, HistoryBar[]>() { [2] = [overlap with { Volume = overlap.Volume + 1 }] }).GetCandles(2));
        Assert.Throws<InvalidDataException>(() => new ClosedSeries(rows[..1], fixture.Warm).GetCandles(2));

        var source = new ClosedSeries(rows, fixture.Warm);
        var close = new ClosedIndicatorSpec(ClosedValueKind.Candle, 2);
        Assert.Throws<ArgumentOutOfRangeException>(() => source.GetCandles(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.GetSeries(close with { IntervalMinutes = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.GetSeries(new(ClosedValueKind.RelativeStrengthIndex, 2)));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.GetSeries(new(ClosedValueKind.MacdTrend, 2)
            { Fast = 2, Slow = 0, Period = 3 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.ValueAt(close, 8 * Minute, -1));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ClosedIndicatorSpec>(
            """{"kind":"Candle","intervalMinutes":2,"method":"forming"}""", ClosedSeriesFixture.Json));
    }

    [Fact]
    public void IndicatorSourceOwnsItsRowsAndWarmHistory()
    {
        var (fixture, expected) = Case("warm-overlap-and-future");
        var source = new ClosedSeries(fixture.Rows, fixture.Warm);
        Array.Clear(fixture.Rows);
        foreach (var history in fixture.Warm.Values)
            Array.Clear(history);
        Assert.Equal(expected.Candles[2], source.GetCandles(2));
        var ema = fixture.Specs.Single(spec => spec.Kind == ClosedValueKind.ExponentialMovingAverage);
        Assert.Same(source.GetSeries(ema), source.GetSeries(ema));
    }

    [Fact]
    public void FirstMismatchReportsTheAffectedSeriesAndTimestamp()
    {
        var (fixture, expected) = Case("known-seeds");
        var index = Array.FindIndex(fixture.Specs, spec => spec.Kind == ClosedValueKind.ExponentialMovingAverage);
        var original = expected.Series[index];
        var changed = original.Values.ToArray();
        changed[2] = 1000;
        expected.Series[index] = original with { Values = changed };
        var error = Assert.Throws<ReplayComparison.Mismatch>(() => ClosedSeriesComparison.Verify(fixture, expected, fixture.Evaluate()));
        Assert.Equal(original.CloseTimes[2], error.Time);
        Assert.Contains("1m ExponentialMovingAverage", error.Message);
        Assert.Contains("1000", error.Message);

        var samples = original.Samples.ToArray();
        samples[0] = 1001;
        expected.Series[index] = expected.Series[index] with { Samples = samples };
        error = Assert.Throws<ReplayComparison.Mismatch>(() => ClosedSeriesComparison.Verify(fixture, expected, fixture.Evaluate()));
        Assert.Equal(fixture.Queries[0].TimeMs, error.Time);
        Assert.Contains("1001", error.Message);
    }

    [Fact(SkipUnless = nameof(HasArchive), Skip = "NEEDS_DATA: SIMULATOR_SERIES_ARCHIVE")]
    public void HistoricalContinuousAndSplitSeriesMatchPythonAndKeepTheirPrefix()
    {
        string PathFor(string name) => Path.Combine(Archive!, name);
        string[] labels = ["continuous", "split"];
        VerifyManifest(PathFor, labels.SelectMany(x => new[] { x + ".json", x + "-expected.json" }).ToArray());
        var root = Environment.GetEnvironmentVariable("SIMULATOR_HISTORY_ARCHIVE")
            ?? throw new InvalidDataException("NEEDS_DATA: SIMULATOR_HISTORY_ARCHIVE");
        var history = new HistoryFixture(Path.Combine(root, "full.json")).Load().Window.Trade;
        const long split = 1796180400000;
        foreach (var name in labels)
        {
            var fixture = ClosedSeriesFixture.Read(PathFor(name + ".json"));
            var expected = SeriesSnapshot.Read(PathFor(name + "-expected.json"));
            Assert.Equal(name == "continuous" ? history : history.Where(bar => bar.Prices.StartMs >= split).ToArray(), fixture.Rows);
            foreach (var (tf, warm) in fixture.Warm)
            {
                var prefix = history.Where(bar => bar.Prices.StartMs < split + tf * Minute);
                Assert.Equal(HistoricalData.AggregateWarm(prefix, 1, tf), warm);
            }

            var actual = fixture.Evaluate();
            ClosedSeriesComparison.Verify(fixture, expected, actual);
            Assert.Equal(new[] { 3943, 788, 262, 65 }, fixture.Intervals.Select(tf => actual.Candles[tf].Count));
            VerifyPrefix(fixture, expected);
        }
    }

    private static void VerifyPrefix(ClosedSeriesFixture fixture, SeriesSnapshot full)
    {
        var cutoff = fixture.Rows[^40].Prices.StartMs;
        var queryIndexes = Enumerable.Range(0, fixture.Queries.Length)
            .Where(i => fixture.Queries[i].TimeMs <= cutoff).ToArray();
        var prefix = fixture with { Rows = fixture.Rows[..^40], Queries = queryIndexes.Select(i => fixture.Queries[i]).ToArray() };
        var candles = full.Candles.ToDictionary(pair => pair.Key,
            pair => (IReadOnlyList<HistoryBar>)pair.Value.Where(bar => bar.Prices.StartMs + pair.Key * Minute <= cutoff).ToArray());
        var series = full.Series.Select(item =>
        {
            var times = item.CloseTimes.TakeWhile(t => t <= cutoff).ToArray();
            return new SeriesOutput(times, item.Values.Take(times.Length).ToArray(), queryIndexes.Select(i => item.Samples[i]).ToArray());
        }).ToArray();
        ClosedSeriesComparison.Verify(prefix, new(candles, series), prefix.Evaluate());
    }

    private static (ClosedSeriesFixture Fixture, SeriesSnapshot Expected) Case(string label)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Small("small.json")));
        var row = doc.RootElement.EnumerateArray().Single(row => row.GetProperty("name").GetString() == label);
        return (ClosedSeriesFixture.Read(row.GetProperty("input")),
            row.GetProperty("expected").Deserialize<SeriesSnapshot>(ClosedSeriesFixture.Json)!);
    }

    private static void VerifyManifest(Func<string, string> path, string[] names)
    {
        S01Fixture.VerifyHashes(path, names);
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path("manifest.json")));
        Assert.Equal("0025a5d81e891234b09cf956e1665345ade254c2", doc.RootElement.GetProperty("pythonCommit").GetString());
    }
}
