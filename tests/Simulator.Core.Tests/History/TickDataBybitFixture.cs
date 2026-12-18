using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Simulator.Core.Tests.History;

internal sealed class TickDataBybitFixture : IDisposable
{
    private static readonly (string Date, string Hash)[] RawFiles =
    [
        ("24", "699f946af201e759d1e7abe3be3b03289cce3bbe43c51535fe4d638a529df332"),
        ("25", "e0f4401b90134ad80428595e9624f5c88da950a55ca083fe9b3440eef5c0a2a1"),
        ("26", "67823984977357d4e02380bbbc745dfc0ae87d81022a59d0d236106201dc1228"),
    ];

    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("simulator-tick-data-");

    internal long Start { get; } = At("2026-11-24T04:29:00Z");
    internal long End { get; } = At("2026-11-26T04:29:00Z");
    internal long WarmStart { get; } = At("2026-11-24T02:45:00Z");

    internal string WriteManifest(string archive)
    {
        var tickSources = new JsonArray();
        var rows = new List<object[]>();
        var tradeIds = new HashSet<string>(StringComparer.Ordinal);
        long activeMinute = -1;
        decimal lastTime = 0;
        foreach (var (day, hash) in RawFiles)
        {
            var path = Path.Combine(archive, "bybit-raw", $"SOLUSDT2026-11-{day}.csv.gz");
            using var stream = File.OpenRead(path);
            VerifyHash(stream, hash, path);
            using var csv = new StreamReader(new GZipStream(stream, CompressionMode.Decompress));
            var header = csv.ReadLine()?.Split(',') ?? throw new InvalidDataException($"Empty tick archive: {path}");
            var timestamp = Column(header, "timestamp");
            var symbol = Column(header, "symbol");
            var price = Column(header, "price");
            var size = Column(header, "size");
            var tradeId = Column(header, "trdMatchID");
            while (csv.ReadLine() is { } line)
            {
                var fields = line.Split(',');
                var time = Number(fields[timestamp]);
                if (time < lastTime || fields[symbol] != "SOLUSDT")
                {
                    throw new InvalidDataException($"Invalid order or market: {path}");
                }

                lastTime = time;
                if (time < Start / 1000m || time >= End / 1000m)
                {
                    continue;
                }

                if (!tradeIds.Add(fields[tradeId]))
                {
                    throw new InvalidDataException($"Duplicate trade ID: {fields[tradeId]}");
                }

                var minute = (long)decimal.Floor(time / 60) * 60_000;
                if (activeMinute != minute)
                {
                    Flush();
                    activeMinute = minute;
                }

                rows.Add([time, fields[symbol], Number(fields[price]), Number(fields[size])]);
            }
        }

        Flush();
        if (tradeIds.Count != 1_119_129 || tickSources.Count != 2_880)
        {
            throw new InvalidDataException($"Unexpected tick coverage: {tradeIds.Count} / {tickSources.Count}");
        }

        var manifest = new JsonObject
        {
            ["market"] = new JsonObject { ["symbol"] = "SOLUSDT", ["contractType"] = "LinearPerpetual", ["settleCoin"] = "USDT" },
            ["period"] = new JsonObject { ["start_ms"] = Start, ["end_ms"] = End },
            ["data"] = new JsonObject
            {
                ["minute_start_ms"] = WarmStart,
                ["source_interval_minutes"] = 1,
                ["instrument"] = CopySource("instrument.json", "b9cb2681487ada004a23471e159816eb606c354b88bbffe5187fb484285c0d37"),
                ["trade"] = new JsonArray(CopySource("trade-warm104.json", "acf136bbeb169c165fe820bdbff90c48b78db043534a6d9891d539780e2d7f55")),
                ["mark"] = new JsonArray(CopySource("mark-warm104.json", "1978752723d52557d33a0da471c4ebfa17a3421be55bcfff7cc2adc5fbe15e98")),
                ["funding"] = new JsonArray(CopySource("funding.json", "575ddffe460dbca3e243a921d01c3667ae1c502fcfb9a7d35be4a9c240b98701")),
                ["warm"] = new JsonObject(),
                ["trade_ticks"] = tickSources,
            },
        };
        var output = Path.Combine(directory.FullName, "manifest.json");
        File.WriteAllText(output, manifest.ToJsonString());
        return output;

        void Flush()
        {
            if (rows.Count == 0)
            {
                return;
            }

            var spec = WriteAsset($"ticks-{activeMinute}.json", JsonSerializer.SerializeToUtf8Bytes(rows));
            spec["minute_ms"] = activeMinute;
            tickSources.Add(spec);
            rows.Clear();
        }

        JsonObject CopySource(string name, string hash)
        {
            var path = Path.Combine(archive, "market", name);
            using var source = File.OpenRead(path);
            VerifyHash(source, hash, path);
            using var content = new MemoryStream();
            source.CopyTo(content);
            return WriteAsset(name, content.ToArray());
        }
    }

    internal static long At(string iso) => DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();

    internal static void VerifyHash(Stream source, string hash, string path)
    {
        if (Convert.ToHexStringLower(SHA256.HashData(source)) != hash)
        {
            throw new InvalidDataException($"{path}: SHA-256 mismatch");
        }

        source.Position = 0;
    }

    private JsonObject WriteAsset(string name, byte[] bytes)
    {
        File.WriteAllBytes(Path.Combine(directory.FullName, name), bytes);
        return new() { ["path"] = name, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes)) };
    }

    private static decimal Number(string value) => decimal.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static int Column(string[] head, string name) =>
        Array.IndexOf(head, name) is var i && i >= 0 ? i : throw new InvalidDataException($"Missing CSV column: {name}");

    public void Dispose() => directory.Delete(recursive: true);
}
