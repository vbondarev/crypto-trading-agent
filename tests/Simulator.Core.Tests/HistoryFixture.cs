using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Simulator.Core;

namespace Simulator.Core.Tests;

internal sealed record LoadedHistory(HistoricalData Data, JsonElement Instrument, HistoryWindow Window);

internal sealed class HistoryFixture
{
    private readonly string directory;
    private readonly JsonElement data;
    private readonly string symbol;
    internal readonly long Start;
    internal readonly long End;
    private readonly long? minuteStart;
    internal Dictionary<string, string> Sources { get; } = new();

    internal HistoryFixture(string path)
    {
        directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            var root = document.RootElement;
            if (root.TryGetProperty("schema_version", out var version)
                && (version.ValueKind != JsonValueKind.Number || !version.TryGetDecimal(out var schema) || schema != 1))
                throw new InvalidDataException($"{path}: unsupported schema_version");
            var market = root.GetProperty("market");
            symbol = Decode($"{path}: market.symbol", () => market.GetProperty("symbol").GetString()!);
            data = root.GetProperty("data").Clone();
            if ((market.TryGetProperty("category", out var category) && category.GetString() != "linear")
                || string.IsNullOrWhiteSpace(symbol) || market.GetProperty("contractType").GetString() != "LinearPerpetual"
                || market.GetProperty("settleCoin").GetString() != "USDT" || data.GetProperty("source_interval_minutes").GetInt32() != 1)
                throw new InvalidDataException($"{path}: invalid market or interval");
            var period = root.GetProperty("period");
            Start = Decode($"{path}: period.start_ms", () => period.GetProperty("start_ms").GetInt64());
            End = Decode($"{path}: period.end_ms", () => period.GetProperty("end_ms").GetInt64());
            minuteStart = data.TryGetProperty("minute_start_ms", out var first) ? Decode($"{path}: data.minute_start_ms", () => first.GetInt64()) : null;
            Add(data.GetProperty("instrument"));
            foreach (var kind in new[] { "trade", "mark", "funding" })
                foreach (var spec in data.GetProperty(kind).EnumerateArray())
                    Add(spec);
            foreach (var entry in data.GetProperty("warm").EnumerateObject())
                Add(entry.Value);
        }
        catch (Exception e) when (IsFormatError(e))
        {
            throw new InvalidDataException($"{path}: invalid manifest: {e.Message}", e);
        }
    }

    private static string Name(JsonElement spec) => spec.GetProperty("path").GetString()!;

    private void Add(JsonElement spec)
    {
        var name = Name(spec);
        var digest = spec.GetProperty("sha256").GetString()!;
        if (!Sources.TryAdd(name, digest) && Sources[name] != digest)
            throw new InvalidDataException($"{name}: conflicting SHA-256");
    }

    internal Dictionary<string, byte[]> Read()
    {
        var files = new Dictionary<string, byte[]>();
        foreach (var (name, digest) in Sources)
        {
            var bytes = File.ReadAllBytes(Path.Combine(directory, name));
            if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != digest)
                throw new InvalidDataException($"{name}: SHA-256 mismatch");
            files.Add(name, bytes);
        }
        return files;
    }

    private static double Number(JsonElement value) => value.ValueKind == JsonValueKind.String
        ? double.Parse(value.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture) : value.GetDouble();

    private static long Integer(JsonElement value) => value.ValueKind == JsonValueKind.String
        ? long.Parse(value.GetString()!, CultureInfo.InvariantCulture) : value.GetInt64();

    private static bool IsFormatError(Exception e) => e is JsonException or FormatException
        or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException or OverflowException;

    private static T Decode<T>(string name, Func<T> decode)
    {
        try { return decode(); }
        catch (Exception e) when (IsFormatError(e))
        {
            throw new InvalidDataException($"{name}: {e.Message}", e);
        }
    }

    private JsonElement Rows(JsonElement spec, Dictionary<string, byte[]> files)
    {
        var name = Name(spec);
        return Decode(name, () =>
        {
            using var doc = JsonDocument.Parse(files[name]);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.GetProperty("retCode").GetInt32() != 0)
                    throw new InvalidDataException($"{name}: Bybit retCode");
                var result = root.GetProperty("result");
                if ((result.TryGetProperty("symbol", out var s) && s.GetString() != symbol)
                    || (result.TryGetProperty("category", out var category) && category.GetString() != "linear"))
                    throw new InvalidDataException($"{name}: market mismatch");
                root = result.GetProperty("list");
            }
            if (root.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException($"{name}: expected list");
            return root.Clone();
        });
    }

    private IEnumerable<HistoryBar> Bars(JsonElement spec, Dictionary<string, byte[]> files, bool trade)
    {
        var rows = Rows(spec, files);
        var index = 0;
        foreach (var row in rows.EnumerateArray())
        {
            yield return Decode($"{Name(spec)}[{index++}]", () =>
            {
                var candle = new Candle(Integer(row[0]), Number(row[1]), Number(row[2]), Number(row[3]), Number(row[4]));
                return trade ? new HistoryBar(candle, Number(row[5]), Number(row[6])) : new HistoryBar(candle);
            });
        }
    }

    private IEnumerable<KeyValuePair<long, double>> Funding(Dictionary<string, byte[]> files)
    {
        foreach (var spec in data.GetProperty("funding").EnumerateArray())
        {
            var index = 0;
            foreach (var row in Rows(spec, files).EnumerateArray())
            {
                yield return Decode($"{Name(spec)}[{index++}]", () =>
                {
                    if (row.GetProperty("symbol").GetString() != symbol)
                        throw new InvalidDataException($"{Name(spec)}: funding symbol mismatch at index {index - 1}");
                    return KeyValuePair.Create(Integer(row.GetProperty("fundingRateTimestamp")), Number(row.GetProperty("fundingRate")));
                });
            }
        }
    }

    internal (HistoricalData Data, JsonElement Instrument) Parse(Dictionary<string, byte[]> files)
    {
        var spec = data.GetProperty("instrument");
        var instrument = Decode(Name(spec), () => Rows(spec, files)[0]);
        var (rules, interval) = Decode(Name(spec), () =>
        {
            if (instrument.GetProperty("symbol").GetString() != symbol
                || instrument.GetProperty("contractType").GetString() != "LinearPerpetual"
                || instrument.GetProperty("settleCoin").GetString() != "USDT")
                throw new InvalidDataException($"{Name(spec)}: instrument mismatch");
            var lot = instrument.GetProperty("lotSizeFilter");
            var tick = instrument.GetProperty("priceFilter").GetProperty("tickSize");
            var rules = new InstrumentRules(decimal.Parse(tick.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture),
                Number(lot.GetProperty("qtyStep")), Number(lot.GetProperty("minOrderQty")),
                lot.TryGetProperty("minNotionalValue", out var minimum) ? Number(minimum) : 0);
            if (rules.PriceTick <= 0 || !double.IsFinite(rules.QuantityStep) || rules.QuantityStep <= 0
                || !double.IsFinite(rules.MinimumQuantity) || rules.MinimumQuantity < 0
                || !double.IsFinite(rules.MinimumNotional) || rules.MinimumNotional < 0)
                throw new InvalidDataException($"{Name(spec)}: invalid instrument limits");
            int? interval = instrument.TryGetProperty("fundingInterval", out var value) && value.ValueKind != JsonValueKind.Null
                ? checked((int)Integer(value)) : null;
            return (rules, interval);
        });
        var trade = data.GetProperty("trade").EnumerateArray().SelectMany(s => Bars(s, files, true));
        var mark = data.GetProperty("mark").EnumerateArray().SelectMany(s => Bars(s, files, false)).Select(b => b.Prices);
        var warm = new Dictionary<int, HistoryBar[]>();
        foreach (var entry in data.GetProperty("warm").EnumerateObject())
        {
            var target = int.Parse(entry.Name, CultureInfo.InvariantCulture);
            warm[target] = HistoricalData.AggregateWarm(Bars(entry.Value, files, true),
                entry.Value.GetProperty("source_interval_minutes").GetInt32(), target);
        }
        return (new HistoricalData(trade, mark, Funding(files), interval, rules, warm), instrument);
    }

    internal HistoryWindow Slice(HistoricalData history) => history.Window(Start, End, minuteStart);

    internal LoadedHistory Load()
    {
        var (history, instrument) = Parse(Read());
        return new(history, instrument, Slice(history));
    }
}
