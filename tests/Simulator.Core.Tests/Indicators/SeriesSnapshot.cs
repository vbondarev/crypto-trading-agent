using System.Text.Json;
using Simulator.Core.History;

namespace Simulator.Core.Tests.Indicators;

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
