using System.Security.Cryptography;
using System.Text.Json;
using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;
using Simulator.Core.Signals;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.History;
using Simulator.Core.Tests.Signals;
using Xunit;

namespace Simulator.Core.Tests.Indicators;

public sealed class ResearchIndicatorTests
{
    private static string Small(string file) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "S02.10", file);
    private static string? Archive => Environment.GetEnvironmentVariable("SIMULATOR_RESEARCH_ARCHIVE");
    public static bool HasArchive => !string.IsNullOrWhiteSpace(Archive);

    private static string Directory => TestFixtures.DirectoryFor("S02.10");

    public static TheoryData<string> SyntheticCases() => TestFixtures.Names(Directory);

    public static TheoryData<string, int, string> IndicatorCases()
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Small("small.json")));
        var cases = new TheoryData<string, int, string>();
        foreach (var input in doc.RootElement.EnumerateArray())
        {
            var name = input.GetProperty("name").GetString()!;
            var index = 0;
            foreach (var indicator in input.GetProperty("series").EnumerateArray())
            {
                cases.Add(name, index++, ResearchFixture.Describe(indicator.GetProperty("argument")));
            }
        }
        return cases;
    }

    [Theory]
    [MemberData(nameof(IndicatorCases))]
    public void SyntheticIndicatorMatchesPinnedReference(string name, int index, string indicator)
    {
        var input = TestFixtures.Case(Directory, name);
        var comparison = ResearchFixture.ReadComparison(input.GetProperty("series")[index]);
        Assert.Equal(indicator, comparison.Description);
        var source = ResearchFixture.ReadSource(input);
        var closeTimes = input.GetProperty("closeTimes").Deserialize<long[]>(SignalScheduleFixture.Json)!;
        ResearchFixture.VerifySeries(name, source, closeTimes, comparison);
    }

    [Theory]
    [MemberData(nameof(SyntheticCases))]
    public void SyntheticCatalogMatchesPinnedReference(string name)
    {
        var fixture = ResearchFixture.Read(TestFixtures.Case(Directory, name));
        fixture.VerifyCatalog();
        fixture.VerifySignals(fixture.Schedule(fixture.Prepare()));
    }

    [Theory]
    [MemberData(nameof(SyntheticCases))]
    public void SyntheticIndicatorPrefixDoesNotLookAhead(string name) =>
        ResearchFixture.Read(TestFixtures.Case(Directory, name)).VerifyPrefix();

    public static TheoryData<int, string, string> InvalidCases()
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Small("invalid.json")));
        var cases = new TheoryData<int, string, string>();
        var index = 0;
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var argument = item.GetProperty("argument");
            var parameters = argument.EnumerateObject().Where(field => field.Name is not ("name" or "tf" or "method"))
                .Select(field => field.Name);
            cases.Add(index++, argument.GetProperty("name").GetString()!, string.Join(", ", parameters));
        }
        return cases;
    }

    [Theory]
    [MemberData(nameof(InvalidCases))]
    public void InvalidParametersMatchReference(int index, string indicator, string parameters)
    {
        var item = TestFixtures.Read(Directory, "invalid.json")[index];
        var argument = item.GetProperty("argument");
        var overflow = item.GetProperty("overflow").GetBoolean();
        var error = Record.Exception(() =>
        {
            var spec = ResearchFixture.ReadSpec(argument);
            var row = new HistoryBar(new(0, 100, 105, 95, 100), 1, 100);
            new ClosedSeries([row]).GetSeries(spec);
        });
        Assert.True(overflow ? error is OverflowException : error is ArgumentException,
            $"{indicator} ({parameters}): {item.GetRawText()}. Error: {error}");
    }

    [Fact]
    public void NonfiniteResearchParametersAreRejected()
    {
        Assert.Throws<ArgumentException>(() =>
            ResearchIndicator.Create("SuperTrend", new Dictionary<string, object?> { ["k"] = double.PositiveInfinity }));
        Assert.Throws<ArgumentException>(() =>
            ResearchIndicator.Create("SuperTrend", new Dictionary<string, object?> { ["k"] = double.NaN }));
    }

    [Fact]
    public void ResearchSpecsOwnParametersAndHaveValueEquality()
    {
        var parameters = new Dictionary<string, object?> { ["period"] = 20, ["atr_period"] = null, ["k"] = 2.0 };
        var spec = ClosedIndicatorSpec.ForResearch("Keltner Channel (Upper)", 1, parameters);
        var defaultSpec = ClosedIndicatorSpec.ForResearch("Keltner Channel (Upper)", 1);
        parameters["k"] = 3;
        var source = new ClosedSeries([new HistoryBar(new(0, 100, 101, 99, 100), 1, 100)]);
        Assert.Equal(defaultSpec, spec);
        Assert.Same(source.GetSeries(defaultSpec), source.GetSeries(spec));
        Assert.NotEqual(spec, ClosedIndicatorSpec.ForResearch("Keltner Channel (Upper)", 1, parameters));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.GetSeries(spec with { IntervalMinutes = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.ValueAt(spec, PreparedReplay.MinuteMs, -1));
    }

    [Fact]
    public void LargeWindowsAreStillUnavailableWhenHistoryIsShort()
    {
        var row = new HistoryBar(new(0, 100, 101, 99, 100), 1, 100);
        var source = new ClosedSeries([row]);
        foreach (var (name, parameter) in new[] { ("Connors RSI", "roc_length"), ("Hull Moving Average", "period"),
                     ("Arnaud Legoux Moving Average", "period"), ("Relative Volatility Index", "period") })
        {
            var spec = ClosedIndicatorSpec.ForResearch(name, 1, new Dictionary<string, object?> { [parameter] = int.MaxValue });
            Assert.Null(Assert.Single(source.GetSeries(spec).Values));
        }
    }

    [Fact(SkipUnless = nameof(HasArchive), Skip = "NEEDS_DATA: SIMULATOR_RESEARCH_ARCHIVE")]
    [Trait("Profile", "Archive")]
    public void HistoricalCatalogAndSignalsMatchPinnedReference()
    {
        const long split = 1796180400000;
        string PathFor(string file) => Path.Combine(Archive!, file);
        VerifyManifest(PathFor, ["continuous-5m.json", "split-15m.json"]);
        var historyRoot = Environment.GetEnvironmentVariable("SIMULATOR_HISTORY_ARCHIVE")
            ?? throw new InvalidDataException("NEEDS_DATA: SIMULATOR_HISTORY_ARCHIVE");
        var history = new HistoryFixture(Path.Combine(historyRoot, "full.json")).Load().Window.Trade;
        foreach (var (name, interval, count) in new[] { ("continuous-5m", 5, 788), ("split-15m", 15, 262) })
        {
            var fixture = ResearchFixture.Read(PathFor(name + ".json"));
            Assert.Equal(interval == 5 ? history : history.Where(bar => bar.Prices.StartMs >= split).ToArray(), fixture.Rows);
            if (interval == 15)
            {
                Assert.Equal(HistoricalData.AggregateWarm(history.Where(bar => bar.Prices.StartMs < split + interval * PreparedReplay.MinuteMs),
                    1, interval), fixture.Warm[interval]);
            }
            else
            {
                Assert.Empty(fixture.Warm);
            }

            Assert.Equal(count, fixture.CloseTimes.Length);
            Assert.All(fixture.Series, comparison => Assert.Contains(comparison.Values, value => value.HasValue));
            fixture.VerifyCatalog();
            fixture.Verify(fixture.Prepare());
            fixture.VerifyPrefix();
        }
    }

    private static void VerifyManifest(Func<string, string> path, string[] files)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path("manifest.json")));
        Assert.Equal("0025a5d81e891234b09cf956e1665345ade254c2", document.RootElement.GetProperty("referenceCommit").GetString());
        var hashes = document.RootElement.GetProperty("fixtureSha256");
        foreach (var file in files)
        {
            Assert.Equal(hashes.GetProperty(file).GetString(), Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path(file)))));
        }
    }
}

internal sealed record ResearchRead(long TimeMs, int Shift, double? Value);
internal sealed record ResearchComparison(string Description, ClosedIndicatorSpec Spec, double?[] Values, ResearchRead[] Samples);

internal sealed record ResearchFixture(string Name, long Start, long End, HistoryBar[] Rows, Dictionary<int, HistoryBar[]> Warm,
    long[] CloseTimes, ResearchComparison[] Series, Dictionary<string, SignalStrategy> Filters,
    Dictionary<string, ExpectedSignalStage> Signals)
{
    private static JsonSerializerOptions Json => SignalScheduleFixture.Json;
    private static readonly ReplayOptions Options = new(100, 1, 0, 0, 1, Exit: "partial", NextOpen: false);

    internal static ResearchFixture Read(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        return Read(document.RootElement);
    }

    internal static ResearchFixture Read(JsonElement input) =>
        new(input.GetProperty("name").GetString()!, input.GetProperty("startMs").GetInt64(), input.GetProperty("endMs").GetInt64(),
            input.GetProperty("rows").Deserialize<HistoryBar[]>(Json)!,
            input.GetProperty("warm").Deserialize<Dictionary<int, HistoryBar[]>>(Json)!,
            input.GetProperty("closeTimes").Deserialize<long[]>(Json)!,
            input.GetProperty("series").EnumerateArray().Select(ReadComparison).ToArray(),
            input.GetProperty("filters").EnumerateObject().ToDictionary(filter => filter.Name, filter => ReadStrategy(filter.Value)),
            input.GetProperty("signals").Deserialize<Dictionary<string, ExpectedSignalStage>>(Json)!);

    internal static ClosedSeries ReadSource(JsonElement input) =>
        new(input.GetProperty("rows").Deserialize<HistoryBar[]>(Json)!,
            input.GetProperty("warm").Deserialize<Dictionary<int, HistoryBar[]>>(Json)!);

    internal static ResearchComparison ReadComparison(JsonElement value)
    {
        var argument = value.GetProperty("argument");
        return new(Describe(argument), ReadSpec(argument), value.GetProperty("values").Deserialize<double?[]>(Json)!,
            value.GetProperty("samples").Deserialize<ResearchRead[]>(Json)!);
    }

    internal static string Describe(JsonElement argument) =>
        argument.GetProperty("name").GetString() + " (" + string.Join(", ",
            argument.EnumerateObject().Where(field => field.Name is not ("name" or "method"))
                .Select(field => $"{field.Name}={field.Value.GetRawText()}")) + ")";

    internal static ClosedIndicatorSpec ReadSpec(JsonElement value)
    {
        var name = value.GetProperty("name").GetString()!;
        if (name == "Constant")
        {
            return new(ClosedValueKind.Constant) { Constant = value.GetProperty("value").GetDouble() };
        }

        var parameters = value.EnumerateObject().Where(property => property.Name is not ("name" or "tf" or "method" or "shift"))
            .ToDictionary(property => property.Name, property => ReadParameter(property.Value));
        return ClosedIndicatorSpec.ForResearch(name, value.GetProperty("tf").GetInt32(), parameters);
    }

    private static object? ReadParameter(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.Number when value.TryGetInt32(out var number) => number,
        JsonValueKind.Number => value.GetDouble(),
        JsonValueKind.String => value.GetString(),
        JsonValueKind.True or JsonValueKind.False => value.GetBoolean(),
        _ => value,
    };

    private static SignalStrategy ReadStrategy(JsonElement filter)
    {
        var left = filter.GetProperty("left");
        Assert.Equal("gt", filter.GetProperty("operator").GetString());
        var condition = new SignalCondition(new(ReadSpec(left), left.TryGetProperty("shift", out var shift) ? shift.GetInt32() : 0),
            SignalOperator.GreaterThan, new(ReadSpec(filter.GetProperty("right"))));
        return new(SignalScheduleMode.UnionCloses, new([[condition]]));
    }

    internal ClosedSeries Prepare()
    {
        var source = new ClosedSeries(Rows, Warm);
        foreach (var comparison in Series)
        {
            source.GetSeries(comparison.Spec);
        }

        return source;
    }

    internal Dictionary<string, ScheduledSignalStage> Schedule(ClosedSeries source) => Filters.ToDictionary(
        filter => filter.Key, filter => StrategySignalScheduler.Build(source, filter.Value, Options, Start, End).Stages[ReplaySignalStage.Entry]);

    internal void VerifyCatalog()
    {
        Assert.Equal(60, ResearchIndicator.Names.Count);
        Assert.Equal(ResearchIndicator.Names, Series.Select(item => item.Spec.ResearchModel!.Name).Distinct().Order(StringComparer.Ordinal));
    }

    internal void Verify(ClosedSeries source)
    {
        foreach (var comparison in Series)
        {
            VerifySeries(Name, source, CloseTimes, comparison);
        }

        VerifySignals(Schedule(source));
    }

    internal static void VerifySeries(string name, ClosedSeries source, long[] closeTimes, ResearchComparison comparison)
    {
        var series = source.GetSeries(comparison.Spec);
        Assert.Equal(closeTimes, series.CloseTimes);
        Assert.Equal(comparison.Values.Length, series.Values.Count);
        for (var i = 0; i < series.Values.Count; i++)
        {
            Compare(name, comparison, comparison.Values[i], series.Values[i], closeTimes[i], 0);
        }

        foreach (var sample in comparison.Samples)
        {
            Compare(name, comparison, sample.Value, source.ValueAt(comparison.Spec, sample.TimeMs, sample.Shift),
                sample.TimeMs, sample.Shift);
        }
    }

    internal void VerifySignals(Dictionary<string, ScheduledSignalStage> schedule)
    {
        Assert.Equal(Signals.Keys.Order(), schedule.Keys.Order());
        foreach (var (family, reference) in Signals)
        {
            Assert.NotEmpty(reference.Events);
            var stage = schedule[family];
            Assert.Equal(reference.Events, stage.Events.Order());
            Assert.Equal(reference.Coverage.Status, stage.Coverage.Status);
            Assert.Equal(reference.Coverage.Groups, stage.Coverage.Groups);
        }
    }

    internal void VerifyPrefix()
    {
        var prefix = Rows[..(Rows.Length * 4 / 5)];
        if (prefix.Length == 0)
        {
            return;
        }

        var source = new ClosedSeries(prefix, Warm);
        var cutoff = prefix[^1].Prices.StartMs + PreparedReplay.MinuteMs;
        var length = CloseTimes.TakeWhile(time => time <= cutoff).Count();
        foreach (var comparison in Series)
        {
            var series = source.GetSeries(comparison.Spec);
            Assert.Equal(CloseTimes.Take(length), series.CloseTimes);
            Assert.Equal(length, series.Values.Count);
            for (var i = 0; i < length; i++)
            {
                Compare(Name, comparison, comparison.Values[i], series.Values[i], CloseTimes[i], 0);
            }
        }
    }

    private static void Compare(string name, ResearchComparison item, double? expected, double? actual, long time, int shift)
    {
        var equal = expected is { } number
            ? actual is { } value && Math.Abs(value - number) <= Math.Max(1e-10, Math.Abs(number) * 1e-10)
            : actual is null;
        Assert.True(equal, $"{name}, {item.Description} at {time}, shift={shift}: expected {expected:R}, got {actual:R}");
    }
}
