using System.Text.Json;
using System.Text.Json.Serialization;
using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Tests.Fixtures;

namespace Simulator.Core.Tests.Indicators;

internal readonly record struct SeriesQuery(long TimeMs, int Shift);
internal sealed record SeriesOutput(IReadOnlyList<long> CloseTimes, IReadOnlyList<double?> Values, IReadOnlyList<double?> Samples);

internal sealed record SeriesSnapshot(Dictionary<int, IReadOnlyList<HistoryBar>> Candles, SeriesOutput[] Series)
{
    internal static SeriesSnapshot Read(string path) => JsonSerializer.Deserialize<SeriesSnapshot>(
        File.ReadAllBytes(path), ClosedSeriesFixture.Json)!;

    internal object Summary() => new
    {
        candles = Candles.Values.Sum(bars => bars.Count),
        indicatorSeries = Series.Count(item => item.CloseTimes.Count > 0),
        points = Series.Sum(item => item.Values.Count),
        samples = Series.Sum(item => item.Samples.Count),
    };
}

internal sealed record ClosedSeriesFixture(HistoryBar[] Rows, Dictionary<int, HistoryBar[]> Warm, int[] Intervals,
    ClosedIndicatorSpec[] Specs, SeriesQuery[] Queries)
{
    internal static JsonSerializerOptions Json { get; } = new(S01Fixture.Json)
    {
        Converters = { new JsonStringEnumConverter<ClosedValueKind>(), new JsonStringEnumConverter<CandleField>() },
    };

    internal static ClosedSeriesFixture Read(string path) => JsonSerializer.Deserialize<ClosedSeriesFixture>(
        File.ReadAllBytes(path), Json)!;

    internal static ClosedSeriesFixture Read(JsonElement input) => input.Deserialize<ClosedSeriesFixture>(Json)!;

    internal ClosedSeriesFixture Prepare() => new(Rows.ToArray(),
        Warm.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray()), Intervals.ToArray(), Specs.ToArray(), Queries.ToArray());

    internal SeriesSnapshot Evaluate()
    {
        var source = new ClosedSeries(Rows, Warm);
        var candles = Intervals.ToDictionary(tf => tf, source.GetCandles);
        var outputs = new SeriesOutput[Specs.Length];
        for (var i = 0; i < Specs.Length; i++)
        {
            var spec = Specs[i];
            var series = spec.Kind == ClosedValueKind.Constant ? null : source.GetSeries(spec);
            var samples = Queries.Select(query => source.ValueAt(spec, query.TimeMs, query.Shift)).ToArray();
            outputs[i] = new(series?.CloseTimes ?? [], series?.Values ?? [], samples);
        }
        return new(candles, outputs);
    }
}
