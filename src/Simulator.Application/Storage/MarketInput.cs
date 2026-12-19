using System.Globalization;
using System.Text.Json;
using Simulator.Application.Studies;

namespace Simulator.Application.Storage;

internal sealed record MarketInput(string Symbol, Minute[] Hours, Minute[] Graph, string Digest, bool Incomplete)
{
    internal const long Hour = 3600000;
    internal const string HourSource = "Bybit linear 60m";

    internal static string? Check(Minute bar, string symbol, long now, int minutes)
    {
        if (minutes == 1)
        {
            return History.Check(bar, symbol, now);
        }

        return minutes != 60 || bar.Source != HourSource || bar.Opened % Hour != 0 ||
            bar.Closed != bar.Opened + Hour || bar.Available < bar.Closed
            ? "неверный интервал H1"
            : History.Check(bar with { Closed = bar.Opened + 60000, Source = ResearchContract.Source }, symbol, now);
    }

    internal static MarketInput Read(History history, Studies.Research run, string symbol,
        List<Minute> earlier, bool incomplete, CancellationToken token)
    {
        var start = run.Conditions.Start.ToUnixTimeMilliseconds();
        var end = run.Conditions.End.ToUnixTimeMilliseconds();
        var revision = long.Parse(run.DataVersion!.Split('-')[0], CultureInfo.InvariantCulture);
        var expected = start;
        var hours = new List<Minute>(earlier);
        var graph = new List<Minute>();
        var stride = Math.Max(1L, (end - start) / 60000 / 1200);
        IEnumerable<Minute> Checked()
        {
            foreach (var m in history.Read(symbol, start, end, revision, token, end))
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

        hours.AddRange(History.Aggregate(Checked(), Hour, null));
        if (expected != end || graph.Count == 0)
        {
            throw new InvalidDataException();
        }
        var digest = ResearchStore.Hash(run.DataVersion + JsonSerializer.Serialize(earlier, ResearchStore.Json));
        return new(symbol, hours.ToArray(), graph.ToArray(), digest, incomplete);
    }
}
