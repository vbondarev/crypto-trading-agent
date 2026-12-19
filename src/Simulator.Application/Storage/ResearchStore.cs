using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Simulator.Application.Studies;

namespace Simulator.Application.Storage;

using Research = Simulator.Application.Studies.Research;

internal sealed partial class ResearchStore : IResearchStore
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string connection;

    public ResearchStore(string directory)
    {
        Directory.CreateDirectory(directory);
        connection = new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory, "research.db"), DefaultTimeout = 5 }.ToString();
        using var db = Open();
        using var schema = db.CreateCommand();
        schema.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS research(
              id TEXT PRIMARY KEY, requestKey TEXT UNIQUE NOT NULL, fingerprint TEXT NOT NULL,
              active INTEGER NOT NULL, record TEXT NOT NULL);
            CREATE UNIQUE INDEX IF NOT EXISTS one_active ON research(active) WHERE active=1;
            CREATE TABLE IF NOT EXISTS ownership(researchId TEXT PRIMARY KEY, owner TEXT NOT NULL, profile TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS owner_runs ON ownership(owner);
            CREATE TABLE IF NOT EXISTS supplements(run TEXT, symbol TEXT, start INTEGER, finish INTEGER,
              revision INTEGER, digest TEXT, PRIMARY KEY(run,symbol,start));
            CREATE TABLE IF NOT EXISTS historyPages(run TEXT, filter TEXT, cursor TEXT, body TEXT,
              issued INTEGER, PRIMARY KEY(run,filter,cursor));
            CREATE TABLE IF NOT EXISTS marketInputs(run TEXT, symbol TEXT, edge INTEGER, body TEXT,
                PRIMARY KEY(run,symbol,edge));
            CREATE TABLE IF NOT EXISTS marketResults(run TEXT PRIMARY KEY, digest TEXT, calculation TEXT, snapshot TEXT);
            CREATE TABLE IF NOT EXISTS changes(version INTEGER PRIMARY KEY AUTOINCREMENT, researchId TEXT, record TEXT);
            CREATE TABLE IF NOT EXISTS candles(id INTEGER PRIMARY KEY AUTOINCREMENT, symbol TEXT, opened INTEGER, body TEXT);
            CREATE INDEX IF NOT EXISTS market ON candles(symbol,opened,id);
            """;
        schema.ExecuteNonQuery();
    }

    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public SqliteConnection Open()
    {
        var db = new SqliteConnection(connection);
        db.Open();
        return db;
    }

    public Research? FindRequest(string key)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT record FROM research WHERE requestKey=$key";
        cmd.Parameters.AddWithValue("$key", key);
        return cmd.ExecuteScalar() is string json ? Decode(json) : null;
    }

    public (int Status, Research? Run) Create(string key, JsonElement body, Conditions? conditions, Func<string> archive, string? trace = null,
        string? owner = null, Guid profile = default)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        if (owner != null)
        {
            key = ScopedKey(owner, key);
        }

        cmd.CommandText = "SELECT fingerprint,record FROM research WHERE requestKey=$key AND ($owner IS NULL OR EXISTS (SELECT 1 FROM ownership WHERE researchId=research.id AND owner=$owner))";
        cmd.Parameters.AddWithValue("$owner", (object?)owner ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$key", key);
        var hash = Hash(body.GetRawText());
        using (var row = cmd.ExecuteReader())
        {
            if (row.Read())
            {
                return row.GetString(0) == hash ? (202, Decode(row.GetString(1))) : (409, null);
            }
        }

        if (conditions is null)
        {
            return (422, null);
        }

        cmd.CommandText = "SELECT 1 FROM research WHERE active=1";
        if (cmd.ExecuteScalar() != null)
        {
            return (409, null);
        }

        var run = new Research(Guid.NewGuid().ToString("N"), conditions, archive(), 0) { OriginalTraceId = trace };
        cmd.CommandText = "INSERT INTO research VALUES($id,$key,$hash,1,'')";
        cmd.Parameters.AddWithValue("$hash", hash);
        cmd.Parameters.AddWithValue("$id", run.Id);
        cmd.ExecuteNonQuery();
        if (owner != null)
        {
            cmd.CommandText = "INSERT INTO ownership VALUES($id,$owner,$profile)";
            cmd.Parameters.AddWithValue("$profile", profile.ToString("N"));
            cmd.ExecuteNonQuery();
        }

        return (202, Save(cmd, run));
    }

    internal static string ScopedKey(string owner, string key) => "profile:" + Hash(owner + ":" + key);

    public (string Owner, Guid Profile)? Access(string id)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT owner,profile FROM ownership WHERE researchId=$id";
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? (reader.GetString(0), Guid.Parse(reader.GetString(1))) : null;
    }

    public Research? Latest(string owner)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT record FROM research JOIN ownership ON researchId=id WHERE owner=$owner ORDER BY research.rowid DESC LIMIT 1";
        cmd.Parameters.AddWithValue("$owner", owner);
        return cmd.ExecuteScalar() is string json ? Decode(json) : null;
    }

    private static Research Decode(string json) => JsonSerializer.Deserialize<Research>(json, Json)!;

    public Research? Read(string? id = null)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = id == null ? "SELECT record FROM research ORDER BY rowid DESC LIMIT 1"
            : "SELECT record FROM research WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", id ?? "");
        return cmd.ExecuteScalar() is string json ? Decode(json) : null;
    }

    public List<Research> Archive(string? owner = null)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT record FROM research WHERE active=0 AND json_extract(record,'$.probe')=0
            AND ($owner IS NULL OR EXISTS (SELECT 1 FROM ownership WHERE researchId=research.id AND owner=$owner))
            ORDER BY rowid DESC
            """;
        cmd.Parameters.AddWithValue("$owner", (object?)owner ?? DBNull.Value);
        using var reader = cmd.ExecuteReader();
        var result = new List<Research>();
        while (reader.Read())
        {
            var run = Decode(reader.GetString(0));
            if (run.State is ResearchStatus.Completed or ResearchStatus.Error or ResearchStatus.MarketReady)
            {
                result.Add(run);
            }
        }

        return result;
    }

    // Условное обновление не позволяет запоздалому ответу сети отменить решение об остановке.
    public Research? Change(Research expected, Research next)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$id", expected.Id);
        cmd.CommandText = "SELECT record FROM research WHERE id=$id AND active=1";
        return cmd.ExecuteScalar() is string value && Decode(value).Version == expected.Version
            ? Save(cmd, next) : null;
    }

    private static Research Save(SqliteCommand cmd, Research run)
    {
        cmd.CommandText = "INSERT INTO changes(researchId) VALUES($id); SELECT last_insert_rowid()";
        var saved = run with { Version = (long)cmd.ExecuteScalar()! };
        cmd.Parameters.AddWithValue("$record", JsonSerializer.Serialize(saved, Json));
        cmd.Parameters.AddWithValue("$active", saved.Active);
        cmd.Parameters.AddWithValue("$version", saved.Version);
        cmd.CommandText = """
            UPDATE research SET record=$record,active=$active WHERE id=$id;
            UPDATE changes SET record=$record WHERE version=$version;
            """;
        cmd.ExecuteNonQuery();
        cmd.Transaction!.Commit();
        return saved;
    }
}
