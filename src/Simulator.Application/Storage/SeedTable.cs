using System.Text.Json;

namespace Simulator.Application.Storage;

// Имена таблиц и полей для SQL берутся только отсюда. Порядок задаёт зависимости.
// Ревизия, поколение, storage_id и last_success принадлежат БД, не поставке.
internal sealed record SeedTable(string Name, string[] Keys, Dictionary<string, Type> Fields)
{
    internal static readonly SeedTable[] Ordered =
    [
        new("coins", ["cmc_id"], new()
        {
            ["cmc_id"] = typeof(long), ["rank"] = typeof(int?), ["symbol"] = typeof(string),
            ["name"] = typeof(string), ["network"] = typeof(string), ["address"] = typeof(string),
            ["instrument_id"] = typeof(long?), ["snapshot_utc"] = typeof(DateTimeOffset),
        }),
        new("instruments", ["id"], new()
        {
            ["id"] = typeof(long), ["exchange"] = typeof(string),
            ["market"] = typeof(string), ["symbol"] = typeof(string),
        }),
        new("news_publishers", ["id"], new()
        {
            ["id"] = typeof(string), ["name"] = typeof(string), ["category"] = typeof(string),
            ["purpose"] = typeof(string), ["competence"] = typeof(string),
            ["reserve"] = typeof(bool), ["selected"] = typeof(bool),
        }),
        new("news_channels", ["id"], new()
        {
            ["id"] = typeof(string), ["publisher"] = typeof(string), ["format"] = typeof(string),
            ["url"] = typeof(string), ["topic"] = typeof(string), ["enabled"] = typeof(bool),
            ["parameters"] = typeof(JsonElement), ["verification"] = typeof(string),
            ["checked_at"] = typeof(DateTimeOffset?), ["automatic"] = typeof(bool),
            ["proof"] = typeof(string), ["limitations"] = typeof(string),
        }),
        new("project_sources", ["symbol", "url"], new()
        {
            ["symbol"] = typeof(string), ["asset"] = typeof(string), ["url"] = typeof(string),
            ["host"] = typeof(string), ["format"] = typeof(string), ["proof"] = typeof(string),
            ["status"] = typeof(string), ["channel_id"] = typeof(string),
        }),
        new("news_directory", ["singleton"], new() { ["singleton"] = typeof(bool) }),
    ];

    internal async Task<JsonElement> ReadAsync(string path, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        using var document = await JsonDocument.ParseAsync(stream, new() { AllowDuplicateProperties = false }, token);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2 ||
            !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out var number) || number != 1 ||
            !root.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Expected version 1 and rows");
        }

        var keys = new HashSet<string>();
        foreach (var row in rows.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            if (row.ValueKind != JsonValueKind.Object || row.EnumerateObject().Count() != Fields.Count ||
                !Fields.All(field => row.TryGetProperty(field.Key, out var value) && Valid(field.Key, field.Value, value)))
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

    private static bool Valid(string field, Type type, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null)
        {
            return field is "rank" or "network" or "address" or "instrument_id" or "purpose" or "checked_at" or "proof";
        }
        if (type == typeof(JsonElement))
        {
            return value.ValueKind == JsonValueKind.Object;
        }
        if (type == typeof(bool))
        {
            return value.ValueKind is JsonValueKind.True or JsonValueKind.False;
        }
        if (type == typeof(string))
        {
            return value.ValueKind == JsonValueKind.String &&
                (field is "competence" or "limitations" or "topic" || !string.IsNullOrWhiteSpace(value.GetString()));
        }
        if (type == typeof(DateTimeOffset) || type == typeof(DateTimeOffset?))
        {
            return value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out _) &&
                (value.GetString()!.EndsWith('Z') || value.GetString()![10..].IndexOfAny(['+', '-']) >= 0);
        }
        return value.ValueKind == JsonValueKind.Number && (type == typeof(int?) ? value.TryGetInt32(out _) : value.TryGetInt64(out _));
    }
}
