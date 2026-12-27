using System.Globalization;
using System.Text.Json;
using Simulator.Application.Storage.CandleHistory;

namespace Simulator.Application.Storage.Repositories;

internal sealed record MarketInput(string Symbol, Minute[] Hours, Minute[] Graph, string Digest, bool Incomplete)
{
    internal const long Hour = 3600000;
    internal const string HourSource = "Bybit linear 60m";
    internal Minute[] Boundaries { get; init; } = [];

    internal static IEnumerable<Minute> StartEdge(Minute[] edges, long start) =>
        edges.Where(m => m.Opened >= start - start % Hour && m.Closed <= start);

    internal static (long From, long To)[] Edges(DateTimeOffset start)
    {
        var end = start.ToUnixTimeMilliseconds();
        var offset = end % Hour;
        if (offset == 0)
        {
            return [];
        }
        (long, long) Left(DateTimeOffset date)
        {
            var instant = date.ToUnixTimeMilliseconds();
            return (instant - 60000, instant - offset + Hour);
        }
        return [(end - offset, end), Left(start.AddDays(-7)), Left(start.AddMonths(-1))];
    }

    internal static string? Check(Minute bar, string symbol, long now, int minutes)
    {
        if (minutes == 1)
        {
            return HistoryPreparation.Check(bar, symbol, now);
        }

        return minutes != 60 || bar.Source != HourSource || bar.Opened % Hour != 0 ||
            bar.Closed != bar.Opened + Hour || bar.Available < bar.Closed
            ? "неверный интервал H1"
            : HistoryPreparation.Check(bar with { Closed = bar.Opened + 60000, Source = ResearchContract.Source }, symbol, now);
    }

    internal static async Task<MarketInput> Read(ICandleReader history, Contracts.Studies.Research run, string symbol,
        List<Minute> earlier, bool incomplete, CancellationToken token)
    {
        var start = run.Conditions.Start.ToUnixTimeMilliseconds();
        var end = run.Conditions.End.ToUnixTimeMilliseconds();
        var revision = long.Parse(run.DataVersion!.Split('-')[0], CultureInfo.InvariantCulture);
        var expected = start;
        var hours = earlier.Where(m => m.Closed - m.Opened == Hour).ToList();
        var edges = earlier.Where(m => m.Closed - m.Opened == 60000).OrderBy(m => m.Opened).ToArray();
        var graph = new List<Minute>();
        var stride = Math.Max(1L, (end - start) / 60000 / 1200);
        async IAsyncEnumerable<Minute> Checked()
        {
            foreach (var edge in StartEdge(edges, start))
            {
                yield return edge;
            }

            await foreach (var m in history.Read(symbol, start, end, revision, token, end))
            {
                if (m.Opened != expected)
                {
                    throw new InvalidDataException();
                }
                if ((expected - start) / 60000 % stride == 0 || m.Closed == end)
                {
                    graph.Add(m);
                }
                expected += 60000;
                yield return m;
            }
        }

        await foreach (var hour in CandleAggregator.Aggregate(Checked(), Hour, null, token))
        {
            hours.Add(hour);
        }
        if (expected != end || graph.Count == 0)
        {
            throw new InvalidDataException();
        }
        var digest = ResearchProtocol.Hash(run.DataVersion + JsonSerializer.Serialize(earlier, ResearchProtocol.Json));
        return new(symbol, [.. hours], [.. graph], digest, incomplete) { Boundaries = edges };
    }
}
