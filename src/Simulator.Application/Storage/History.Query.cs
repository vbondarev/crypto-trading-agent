namespace Simulator.Application.Storage;

internal sealed partial class History
{
    internal static IEnumerable<Minute> Aggregate(IEnumerable<Minute> rows, long scale, long? decision)
    {
        Minute? first = null;
        long count = 0;
        foreach (var row in rows)
        {
            if (row.Opened % scale == 0)
            {
                first = row;
                count = 1;
            }
            else if (first != null && first.Closed == row.Opened)
            {
                first = first with
                {
                    High = Math.Max(first.High!.Value, row.High!.Value),
                    Low = Math.Min(first.Low!.Value, row.Low!.Value),
                    Close = row.Close,
                    Closed = row.Closed,
                    Volume = first.Volume + row.Volume,
                    Available = Math.Max(first.Available, row.Available),
                };
                count++;
            }
            else
            {
                first = null;
            }

            if (first != null && count * 60000 == scale)
            {
                if (decision == null || first.Available < decision)
                {
                    yield return first;
                }

                first = null;
            }
        }
    }

    internal long? Pinned(string id, string symbol, long from, long to)
    {
        using var db = store.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT revision FROM supplements WHERE run=$id AND symbol=$symbol AND start<=$from AND finish>=$to LIMIT 1";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$symbol", symbol);
        cmd.Parameters.AddWithValue("$from", from);
        cmd.Parameters.AddWithValue("$to", to);
        return cmd.ExecuteScalar() as long?;
    }

    internal void Pin(string id, string symbol, long from, long to, long revision, string digest)
    {
        using var db = store.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO supplements VALUES($id,$symbol,$from,$to,$revision,$hash)";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$symbol", symbol);
        cmd.Parameters.AddWithValue("$from", from);
        cmd.Parameters.AddWithValue("$to", to);
        cmd.Parameters.AddWithValue("$revision", revision);
        cmd.Parameters.AddWithValue("$hash", digest);
        cmd.ExecuteNonQuery();
    }

    internal IEnumerable<(long From, long To, long? Revision)> Parts(string id, string symbol, long from, long to)
    {
        var segments = new List<(long From, long To, long? Revision)>();
        using var db = store.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT start,finish,revision FROM supplements WHERE run=$id AND symbol=$symbol AND finish>$from AND start<$to ORDER BY start";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$symbol", symbol);
        cmd.Parameters.AddWithValue("$from", from);
        cmd.Parameters.AddWithValue("$to", to);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var start = Math.Max(from, reader.GetInt64(0));
            if (from < start)
            {
                segments.Add((from, start, null));
            }

            from = Math.Min(to, reader.GetInt64(1));
            segments.Add((start, from, reader.GetInt64(2)));
        }

        if (from < to)
        {
            segments.Add((from, to, null));
        }

        return segments;
    }

    internal string? Page(string run, string filter, string? cursor, bool previous = false)
    {
        using var db = store.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT body FROM historyPages WHERE run=$run AND filter=$filter AND " +
            (previous ? "json_extract(body,'$.next')=$cursor" : "cursor=$cursor");
        cmd.Parameters.AddWithValue("$run", run);
        cmd.Parameters.AddWithValue("$filter", filter);
        cmd.Parameters.AddWithValue("$cursor", cursor ?? "");
        return cmd.ExecuteScalar() as string;
    }

    internal void RecordPage(string run, string filter, string? cursor, string text)
    {
        using var db = store.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO historyPages VALUES($run,$filter,$cursor,$body,unixepoch())";
        cmd.Parameters.AddWithValue("$run", run);
        cmd.Parameters.AddWithValue("$filter", filter);
        cmd.Parameters.AddWithValue("$cursor", cursor ?? "");
        cmd.Parameters.AddWithValue("$body", text);
        cmd.ExecuteNonQuery();
    }
}
