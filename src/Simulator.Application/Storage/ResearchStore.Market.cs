using System.Text.Json;

namespace Simulator.Application.Storage;

internal sealed partial class ResearchStore
{
    internal void PinHours(string id, string symbol, long edge, Minute[] rows)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT OR IGNORE INTO marketInputs VALUES($id,$symbol,$edge,$body)";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$symbol", symbol);
        cmd.Parameters.AddWithValue("$edge", edge);
        cmd.Parameters.AddWithValue("$body", JsonSerializer.Serialize(rows, Json));
        cmd.ExecuteNonQuery();
    }

    internal List<Minute> Earlier(string id, string symbol)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT body FROM marketInputs WHERE run=$id AND symbol=$symbol ORDER BY edge";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$symbol", symbol);
        using var reader = cmd.ExecuteReader();
        var bars = new List<Minute>();
        while (reader.Read())
        {
            bars.AddRange(JsonSerializer.Deserialize<Minute[]>(reader.GetString(0), Json)!);
        }
        return bars;
    }
}
