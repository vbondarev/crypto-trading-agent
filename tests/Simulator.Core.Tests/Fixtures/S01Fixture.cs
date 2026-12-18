using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Simulator.Core.Replay;
using Simulator.Core.Tests.Replay;

namespace Simulator.Core.Tests.Fixtures;

internal static class S01Fixture
{
    internal const double MoneyTolerance = 1e-9;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    internal static void VerifyWindow(string directory, string prefix)
    {
        string FileFor(string name) => Path.Combine(directory, name);
        var input = prefix + "-input.json";
        var expected = prefix + "-expected.json";
        VerifyHashes(FileFor, [input, expected]);
        var oracle = JsonSerializer.Deserialize<ReplayResult>(File.ReadAllBytes(FileFor(expected)), Json)
            ?? throw new InvalidDataException("Пустой эталон S01.");
        var replay = Prepare(FileFor(input));
        ReplayComparison.Verify(oracle, ReplayEngine.Run(replay), replay.Instrument);
    }

    internal static void VerifyHashes(Func<string, string> pathFor, string[] filenames)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(pathFor("manifest.json")));
        var hashes = manifest.RootElement.GetProperty("fixtureSha256");
        foreach (var filename in filenames)
        {
            var actual = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(pathFor(filename))));
            var expected = hashes.GetProperty(filename).GetString();
            if (actual != expected)
            {
                throw new InvalidDataException($"Контрольная сумма {filename}: ожидалось {expected}, получено {actual}.");
            }
        }
    }

    internal static PreparedReplay Prepare(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        return Prepare(document.RootElement);
    }

    internal static PreparedReplay Prepare(JsonElement root, string? side = null)
    {
        var instrument = root.GetProperty("instrument").Deserialize<InstrumentRules>(Json)
            ?? throw new InvalidDataException("Отсутствуют параметры инструмента.");
        var options = root.GetProperty("options").Deserialize<ReplayOptions>(Json)
            ?? throw new InvalidDataException("Отсутствуют настройки исполнения.");
        if (side is not null)
        {
            return new PreparedReplay(ReadBars(root.GetProperty("trade")), ReadBars(root.GetProperty("mark")),
                root.GetProperty("startMs").GetInt64(), root.GetProperty("endMs").GetInt64(),
                root.GetProperty("signals").Deserialize<long[]>(Json)!, instrument, options with { Side = side });
        }

        return new PreparedReplay(ReadBars(root.GetProperty("trade")), ReadBars(root.GetProperty("mark")),
            root.GetProperty("startMs").GetInt64(), root.GetProperty("endMs").GetInt64(),
            root.GetProperty("signalMs").GetInt64(), instrument, options);
    }

    internal static Candle[] ReadBars(JsonElement rows) => rows.EnumerateArray().Select(row =>
    {
        if (row.GetArrayLength() != 5)
        {
            throw new InvalidDataException("Свеча должна содержать метку времени и четыре цены.");
        }

        return new Candle(row[0].GetInt64(), row[1].GetDouble(), row[2].GetDouble(),
            row[3].GetDouble(), row[4].GetDouble());
    }).ToArray();
}
