using System.Text.Json;

namespace Simulator.Application.Storage;

internal sealed partial class History
{
    internal IEnumerable<Minute> Read(string symbol, long from, long to, long revision, CancellationToken token)
    {
        using var db = store.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT opened,body FROM candles WHERE id IN
              (SELECT max(id) FROM candles WHERE symbol=$symbol AND opened >= $from AND opened < $to
                AND id <= $revision GROUP BY opened) ORDER BY opened
            """;
        cmd.Parameters.AddWithValue("$symbol", symbol);
        cmd.Parameters.AddWithValue("$from", from);
        cmd.Parameters.AddWithValue("$to", to);
        cmd.Parameters.AddWithValue("$revision", revision);
        using var rows = cmd.ExecuteReader();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            Minute? item;
            try
            {
                item = JsonSerializer.Deserialize<Minute>(rows.GetString(1), ResearchStore.Json);
            }
            catch (JsonException)
            {
                continue;
            }

            if (item != null && item.Opened == rows.GetInt64(0) && Check(item, symbol, now) == null)
            {
                yield return item;
            }
        }
    }

    internal long Revision()
    {
        using var db = store.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT coalesce(max(id),0) FROM candles";
        return (long)cmd.ExecuteScalar()!;
    }

    internal static IEnumerable<(long From, long To)> Gaps(IEnumerable<Minute> candles, long from, long to)
    {
        foreach (var item in candles)
        {
            if (item.Opened > from)
            {
                yield return (from, item.Opened);
            }

            from = item.Closed;
        }

        if (from < to)
        {
            yield return (from, to);
        }
    }
}
