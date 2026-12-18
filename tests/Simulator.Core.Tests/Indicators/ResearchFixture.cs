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
