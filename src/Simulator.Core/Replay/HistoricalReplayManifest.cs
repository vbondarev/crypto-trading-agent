using System.Collections.ObjectModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Simulator.Core.History;

namespace Simulator.Core.Replay;

public sealed class HistoricalReplayManifest
{
    private readonly string directory;
    private readonly JsonElement data;
    private readonly JsonElement market;
    private readonly Dictionary<string, string> sources = new(StringComparer.Ordinal);
    private readonly string symbol;
    public long Start { get; }
    public long End { get; }
    public string Symbol => symbol;
    private readonly long? minuteStart;
    private readonly JsonElement[] tradeTicks;
    public IReadOnlyDictionary<string, string> Sources { get; }

    public HistoricalReplayManifest(string path) : this(path, File.ReadAllBytes(path))
    {
    }

    public HistoricalReplayManifest(string path, ReadOnlyMemory<byte> content)
    {
        directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        try
        {
            using var document = JsonDocument.Parse(content);
            var root = document.RootElement;
            if (root.TryGetProperty("schema_version", out var version)
                && (version.ValueKind != JsonValueKind.Number || !version.TryGetDecimal(out var schema) || schema != 1))
            {
                throw new InvalidDataException($"{path}: unsupported schema_version");
            }

            market = root.GetProperty("market").Clone();
            symbol = Decode($"{path}: market.symbol", () => market.GetProperty("symbol").GetString()!);
            data = root.GetProperty("data").Clone();
            if ((market.TryGetProperty("category", out var category) && category.GetString() != "linear")
                || string.IsNullOrWhiteSpace(symbol) || market.GetProperty("contractType").GetString() != "LinearPerpetual"
                || market.GetProperty("settleCoin").GetString() != "USDT" || data.GetProperty("source_interval_minutes").GetInt32() != 1)
            {
                throw new InvalidDataException($"{path}: invalid market or interval");
            }

            var period = root.GetProperty("period");
            Start = Decode($"{path}: period.start_ms", () => period.GetProperty("start_ms").GetInt64());
            End = Decode($"{path}: period.end_ms", () => period.GetProperty("end_ms").GetInt64());
            minuteStart = data.TryGetProperty("minute_start_ms", out var first) ? Decode($"{path}: data.minute_start_ms", () => first.GetInt64()) : null;
            Add(data.GetProperty("instrument"));
            foreach (var kind in new[] { "trade", "mark", "funding" })
            {
                foreach (var spec in data.GetProperty(kind).EnumerateArray())
                {
                    Add(spec);
                }
            }

            foreach (var entry in data.GetProperty("warm").EnumerateObject())
            {
                Add(entry.Value);
            }

            tradeTicks = data.TryGetProperty("trade_ticks", out var ticks) ? ticks.EnumerateArray().ToArray() : [];
            foreach (var spec in tradeTicks)
            {
                Add(spec);
            }

            Sources = new ReadOnlyDictionary<string, string>(sources);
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
        if (!sources.TryAdd(name, digest) && sources[name] != digest)
        {
            throw new InvalidDataException($"{name}: conflicting SHA-256");
        }
    }

    internal Dictionary<string, byte[]> ReadSources(IReadOnlySet<string>? skipDecoding = null)
    {
        var files = new Dictionary<string, byte[]>();
        foreach (var (name, digest) in Sources)
        {
            var path = Path.Combine(directory, name);
            if (skipDecoding?.Contains(name) == true)
            {
                using var source = File.OpenRead(path);
                VerifyDigest(name, SHA256.HashData(source), digest);
                continue;
            }

            var bytes = File.ReadAllBytes(path);
            VerifyDigest(name, SHA256.HashData(bytes), digest);
            files.Add(name, bytes);
        }
        return files;
    }

    private static void VerifyDigest(string name, byte[] actual, string expected)
    {
        if (Convert.ToHexStringLower(actual) != expected)
        {
            throw new InvalidDataException($"{name}: SHA-256 mismatch");
        }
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
                {
                    throw new InvalidDataException($"{name}: Bybit retCode");
                }

                var result = root.GetProperty("result");
                if ((result.TryGetProperty("symbol", out var s) && s.GetString() != symbol)
                    || (result.TryGetProperty("category", out var category) && category.GetString() != "linear"))
                {
                    throw new InvalidDataException($"{name}: market mismatch");
                }

                root = result.GetProperty("list");
            }
            if (root.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException($"{name}: expected list");
            }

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
                    {
                        throw new InvalidDataException($"{Name(spec)}: funding symbol mismatch at index {index - 1}");
                    }

                    return KeyValuePair.Create(Integer(row.GetProperty("fundingRateTimestamp")), Number(row.GetProperty("fundingRate")));
                });
            }
        }
    }

    internal (HistoricalData Data, JsonElement Instrument) ParseSources(Dictionary<string, byte[]> files,
        ValidatedCandleRows? cached = null)
    {
        var spec = data.GetProperty("instrument");
        var instrument = Decode(Name(spec), () => Rows(spec, files)[0]);
        var (rules, interval) = Decode(Name(spec), () =>
        {
            if (instrument.GetProperty("symbol").GetString() != symbol
                || instrument.GetProperty("contractType").GetString() != "LinearPerpetual"
                || instrument.GetProperty("settleCoin").GetString() != "USDT")
            {
                throw new InvalidDataException($"{Name(spec)}: instrument mismatch");
            }

            var lot = instrument.GetProperty("lotSizeFilter");
            var tick = instrument.GetProperty("priceFilter").GetProperty("tickSize");
            var rules = new InstrumentRules(decimal.Parse(tick.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture),
                Number(lot.GetProperty("qtyStep")), Number(lot.GetProperty("minOrderQty")),
                lot.TryGetProperty("minNotionalValue", out var minimum) ? Number(minimum) : 0)
            {
                PriceScale = instrument.TryGetProperty("priceScale", out var scale) && scale.ValueKind != JsonValueKind.Null
                    ? checked((int)Integer(scale)) : null,
            };
            if (rules.PriceTick <= 0 || !double.IsFinite(rules.QuantityStep) || rules.QuantityStep <= 0
                || !double.IsFinite(rules.MinimumQuantity) || rules.MinimumQuantity < 0
                || !double.IsFinite(rules.MinimumNotional) || rules.MinimumNotional < 0
                || rules.PriceScale is < 0 or > 15)
            {
                throw new InvalidDataException($"{Name(spec)}: invalid instrument limits");
            }

            int? interval = instrument.TryGetProperty("fundingInterval", out var value) && value.ValueKind != JsonValueKind.Null
                ? checked((int)Integer(value)) : null;
            return (rules, interval);
        });
        var trade = cached?.Trade ?? data.GetProperty("trade").EnumerateArray().SelectMany(s => Bars(s, files, true));
        var mark = cached?.Mark ?? data.GetProperty("mark").EnumerateArray().SelectMany(s => Bars(s, files, false)).Select(b => b.Prices);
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

    private TradeTickBatch ReadTradeTicks(JsonElement spec, Dictionary<string, byte[]> files) =>
        Decode(Name(spec), () =>
        {
            var minute = spec.GetProperty("minute_ms").GetInt64();
            var trades = Rows(spec, files).EnumerateArray().Select(row =>
            {
                if (row.GetArrayLength() != 4)
                {
                    throw new InvalidDataException($"{Name(spec)}: expected time, symbol, price and quantity in each trade.");
                }

                return new TradeTick(TradeNumber(row[0]), row[1].GetString()!, TradeNumber(row[2]), TradeNumber(row[3]));
            }).ToArray();
            return new TradeTickBatch(minute, Array.AsReadOnly(trades));
        });

    private static decimal TradeNumber(JsonElement value) =>
        value.ValueKind == JsonValueKind.String
            ? decimal.Parse(value.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture)
            : value.GetDecimal();

    private LoadedReplayHistory LoadVerified(Dictionary<string, byte[]> files, ValidatedCandleRows? cached = null,
        bool includeCandleOpen = false)
    {
        var (history, instrument) = ParseSources(files, cached);
        var window = Slice(history);
        var result = new LoadedReplayHistory(history, instrument, window, cached is not null);
        if (tradeTicks.Length == 0)
        {
            return result;
        }

        var batches = tradeTicks.Select(spec => ReadTradeTicks(spec, files)).ToArray();
        var offset = (int)((Start - window.Trade[0].Prices.StartMs) / PreparedReplay.MinuteMs);
        var tradeWindow = new ArraySegment<HistoryBar>(window.Trade, offset, window.ExecutionTrade.Length);
        PreparedReplay.ValidateTickMinutes(tradeWindow, window.ExecutionTrade, Start, End, symbol, batches, includeCandleOpen);
        return result with { TradeTicks = Array.AsReadOnly(batches) };
    }

    public LoadedReplayHistory Load() => Load(includeCandleOpen: false);

    public LoadedReplayHistory Load(bool includeCandleOpen) => LoadVerified(ReadSources(), includeCandleOpen: includeCandleOpen);

    public LoadedReplayHistory LoadCached(string? cacheDirectory = null)
    {
        var minuteSpecs = new[] { data.GetProperty("trade"), data.GetProperty("mark") };
        var hashes = minuteSpecs.Select(array => array.EnumerateArray().Select(spec => Sources[Name(spec)]).ToArray()).ToArray();
        var key = ValidatedCandleCache.Key(market, hashes);
        var path = Path.Combine(Path.GetFullPath(cacheDirectory ?? Path.Combine(directory, ".simulator-cache")),
            Convert.ToHexStringLower(key) + ".bin");
        var cached = ValidatedCandleCache.Read(path, key);
        if (cached is not null)
        {
            var skip = minuteSpecs.SelectMany(array => array.EnumerateArray().Select(Name)).ToHashSet(StringComparer.Ordinal);
            skip.Remove(Name(data.GetProperty("instrument")));
            skip.ExceptWith(data.GetProperty("funding").EnumerateArray().Select(Name));
            skip.ExceptWith(data.GetProperty("warm").EnumerateObject().Select(pair => Name(pair.Value)));
            skip.ExceptWith(tradeTicks.Select(Name));
            return LoadVerified(ReadSources(skip), cached);
        }

        var loaded = Load();
        ValidatedCandleCache.Write(path, key, loaded.Data.FullRows);
        return loaded;
    }
}
