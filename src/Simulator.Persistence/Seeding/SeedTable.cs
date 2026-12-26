using System.Text.Json;

namespace Simulator.Persistence.Seeding;

// Имена таблиц и полей для SQL берутся только отсюда. Порядок задаёт зависимости.
// Ревизия, поколение, storage_id и last_success принадлежат БД, не поставке.
internal sealed record SeedTable(string Name, string[] Keys, Dictionary<string, Func<JsonElement, bool>> Fields, int Version = 1)
{
    private static readonly Dictionary<string, Func<JsonElement, bool>> InstrumentFields = new()
    {
        ["exchange"] = NonBlankString, ["market"] = NonBlankString, ["symbol"] = NonBlankString,
    };

    internal static readonly SeedTable[] Ordered =
    [
        new("instruments", ["exchange", "market", "symbol"], InstrumentFields, Version: 2),
        new("coins", ["id"], new()
        {
            ["id"] = PositiveInteger, ["symbol"] = CoinText,
            ["name"] = CoinText, ["network"] = Network,
            ["instrument"] = OrNull(value => HasFields(value, InstrumentFields)),
        }, Version: 4),
        new("news_publishers", ["id"], new()
        {
            ["id"] = NonBlankString, ["name"] = NonBlankString, ["category"] = NonBlankString,
            ["purpose"] = OrNull(NonBlankString), ["competence"] = IsString,
            ["reserve"] = IsBoolean, ["selected"] = IsBoolean,
        }),
        new("news_channels", ["id"], new()
        {
            ["id"] = NonBlankString, ["publisher"] = NonBlankString, ["format"] = NonBlankString,
            ["url"] = NonBlankString, ["topic"] = IsString, ["enabled"] = IsBoolean,
            ["parameters"] = IsObject, ["verification"] = NonBlankString,
            ["checked_at"] = OrNull(TimestampWithOffset), ["automatic"] = IsBoolean,
            ["proof"] = OrNull(NonBlankString), ["limitations"] = IsString,
        }),
        new("project_sources", ["symbol", "url"], new()
        {
            ["symbol"] = NonBlankString, ["asset"] = NonBlankString, ["url"] = NonBlankString,
            ["host"] = NonBlankString, ["format"] = NonBlankString, ["proof"] = OrNull(NonBlankString),
            ["status"] = NonBlankString, ["channel_id"] = NonBlankString,
        }, Version: 2),
        new("news_directory", ["singleton"], new() { ["singleton"] = IsBoolean }),
    ];

    internal IEnumerable<string> Columns => Fields.Keys.Select(name => name == "instrument" ? "instrument_id" : name);

    internal async Task<JsonElement> ReadAsync(string path, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        using var document = await JsonDocument.ParseAsync(stream, new() { AllowDuplicateProperties = false }, token);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2 ||
            !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out var number) || number != Version ||
            !root.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"Expected version {Version} and rows");
        }

        var keys = new HashSet<string>();
        foreach (var row in rows.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            if (!HasFields(row, Fields))
            {
                throw new InvalidDataException("Invalid field set or type");
            }
            if (!keys.Add(JsonSerializer.Serialize(Keys.Select(row.GetProperty))))
            {
                throw new InvalidDataException("Duplicate key");
            }
        }
        return rows.Clone();
    }

    private static bool HasFields(JsonElement value, IReadOnlyDictionary<string, Func<JsonElement, bool>> fields) =>
        IsObject(value) && value.EnumerateObject().Count() == fields.Count &&
        fields.All(field => value.TryGetProperty(field.Key, out var entry) && field.Value(entry));

    private static Func<JsonElement, bool> OrNull(Func<JsonElement, bool> validate) =>
        value => value.ValueKind == JsonValueKind.Null || validate(value);

    private static bool IsObject(JsonElement value) => value.ValueKind == JsonValueKind.Object;
    private static bool IsString(JsonElement value) => value.ValueKind == JsonValueKind.String;
    private static bool IsBoolean(JsonElement value) => value.ValueKind is JsonValueKind.True or JsonValueKind.False;
    private static bool NonBlankString(JsonElement value) => IsString(value) && !string.IsNullOrWhiteSpace(value.GetString());

    private static bool CoinText(JsonElement value) => IsString(value) && value.GetString() is { Length: > 0 } text &&
        text.Trim() == text && !text.Any(char.IsControl);

    private static bool PositiveInteger(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) && number > 0;

    private static bool Network(JsonElement value) =>
        IsObject(value) && value.EnumerateObject().All(entry => entry.Value.ValueKind is JsonValueKind.String or JsonValueKind.Null &&
            CoinNetworks.Valid(entry.Name, entry.Value.GetString()));

    private static bool TimestampWithOffset(JsonElement value)
    {
        if (!IsString(value) || !value.TryGetDateTimeOffset(out _))
        {
            return false;
        }
        var text = value.GetString()!;
        return text.EndsWith('Z') || text[10..].IndexOfAny(['+', '-']) >= 0;
    }
}
