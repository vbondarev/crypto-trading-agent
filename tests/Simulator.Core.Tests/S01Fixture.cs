using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Simulator.Core;

namespace Simulator.Core.Tests;

internal static class S01Fixture
{
    internal const double MoneyTolerance = 1e-9;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    internal static string PathFor(string filename) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "S01", filename);

    internal static ReplayResult Expected =>
        JsonSerializer.Deserialize<ReplayResult>(File.ReadAllBytes(PathFor("sol-014-expected.json")), Json)
        ?? throw new InvalidDataException("Пустой эталон S01.");

    internal static void VerifyHashes()
    {
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(PathFor("manifest.json")));
        var hashes = manifest.RootElement.GetProperty("fixtureSha256");
        foreach (var filename in new[] { "sol-014-input.json", "sol-014-expected.json" })
        {
            var actual = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(PathFor(filename))));
            var expected = hashes.GetProperty(filename).GetString();
            if (actual != expected)
                throw new InvalidDataException($"Контрольная сумма {filename}: ожидалось {expected}, получено {actual}.");
        }
    }

    internal static PreparedReplay Prepare(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = document.RootElement;
        var instrument = root.GetProperty("instrument").Deserialize<InstrumentRules>(Json)
            ?? throw new InvalidDataException("Отсутствуют параметры инструмента.");
        var options = root.GetProperty("options").Deserialize<ReplayOptions>(Json)
            ?? throw new InvalidDataException("Отсутствуют настройки исполнения.");
        return new PreparedReplay(ReadBars(root.GetProperty("trade")), ReadBars(root.GetProperty("mark")),
            root.GetProperty("startMs").GetInt64(), root.GetProperty("endMs").GetInt64(),
            root.GetProperty("signalMs").GetInt64(), instrument, options);
    }

    private static Candle[] ReadBars(JsonElement rows) => rows.EnumerateArray().Select(row =>
    {
        if (row.GetArrayLength() != 5)
            throw new InvalidDataException("Свеча должна содержать метку времени и четыре цены.");
        return new Candle(row[0].GetInt64(), row[1].GetDouble(), row[2].GetDouble(),
            row[3].GetDouble(), row[4].GetDouble());
    }).ToArray();
}
