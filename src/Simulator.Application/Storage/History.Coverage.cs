using System.Text.Json;

namespace Simulator.Application.Storage;

internal sealed partial class History
{
    internal IEnumerable<Minute> Read(string symbol, long from, long to, long revision, CancellationToken token,
        long? end = null, long? decision = null)
    {
        using var db = store.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = end.HasValue ? """
            SELECT opened,body FROM candles WHERE symbol=$symbol AND opened >= $from AND opened < $to
              AND id <= $revision ORDER BY opened,id
            """ : """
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
        Minute? selected = null;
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
                if (!end.HasValue)
                {
                    yield return item;
                    continue;
                }

                if (selected != null && item.Opened != selected.Opened)
                {
                    yield return selected;
                    selected = null;
                }

                // Для решения нужна уже опубликованная версия. В описании при отсутствии
                // таких версий допустима первая зафиксированная финализация, но не её поправки.
                if (decision.HasValue && item.Available >= decision.Value)
                {
                    continue;
                }

                if (selected == null || (item.Available < end.Value &&
                    (selected.Available >= end.Value || item.Available > selected.Available)) ||
                    (selected.Available >= end.Value && item.Available < selected.Available))
                {
                    selected = item;
                }
            }
        }

        if (selected != null)
        {
            yield return selected;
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
