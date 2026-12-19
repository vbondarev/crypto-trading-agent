using System.Text.Json;
using Simulator.Application.Studies;

namespace Simulator.Application.Storage;

using Research = Simulator.Application.Studies.Research;

internal sealed partial class ResearchStore
{
    internal string? Snapshot(string id, string owner)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT snapshot FROM marketResults m JOIN ownership o ON o.researchId=m.run
            JOIN research r ON r.id=m.run WHERE m.run=$id AND o.owner=$owner AND r.active=0
            AND json_extract(r.record,'$.state')=json_extract($state,'$') AND json_extract(r.record,'$.marketDigest')=m.digest
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$owner", owner);
        cmd.Parameters.AddWithValue("$state", JsonSerializer.Serialize(ResearchStatus.MarketReady, Json));
        return cmd.ExecuteScalar() as string;
    }

    internal string? Calculation(string id)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT calculation FROM marketResults WHERE run=$id";
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteScalar() as string;
    }

    internal void SaveCalculation(string id, string json)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO marketResults(run,digest,calculation)
            SELECT id,$digest,$json FROM research WHERE id=$id AND active=1
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$digest", Hash(json));
        cmd.Parameters.AddWithValue("$json", json);
        cmd.ExecuteNonQuery();
    }

    internal bool AcceptMarket(Research expected, string digest, MarketAnalysis.Report report)
    {
        if (expected is not { Active: true, Cancelling: false, Sequence: 1, ContextRead: true, Session: not null } ||
            expected.Id != report.Run || expected.DataVersion != report.Version ||
            expected.InstructionVersion != report.Instructions || expected.MethodologyVersion != report.Method)
        {
            return false;
        }
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT record FROM research WHERE id=$id AND active=1";
        cmd.Parameters.AddWithValue("$id", expected.Id);
        if (cmd.ExecuteScalar() is not string json || Decode(json) is not { Cancelling: false } run ||
            run.Session != expected.Session || run.Generation != expected.Generation || run.Sequence != 1)
        {
            return false;
        }
        cmd.CommandText = "UPDATE marketResults SET snapshot=$snapshot WHERE run=$id AND digest=$digest AND snapshot IS NULL";
        cmd.Parameters.AddWithValue("$snapshot", JsonSerializer.Serialize(report, Json));
        cmd.Parameters.AddWithValue("$digest", digest);
        if (cmd.ExecuteNonQuery() != 1)
        {
            return false;
        }
        Save(cmd, run with { Sequence = 2, MarketDigest = digest, Action = "Результат рынка принят" });
        return true;
    }
}
