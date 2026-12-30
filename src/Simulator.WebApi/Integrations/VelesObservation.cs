using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Simulator.WebApi.Integrations;

// Отдельная проекция для сопоставления. Никаких свободных описаний, ссылок или параметров подключения.
internal sealed record VelesObservation(string Source, string Kind, int Page, DateTimeOffset Retrieved,
    string Fingerprint, JsonNode Data, string Coverage)
{
    public string[]? Missing { get; init; }

    internal static VelesObservation Create(VelesQuery query, JsonElement response)
    {
        if (response.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array) ||
            response.ValueKind == JsonValueKind.Object &&
            (response.TryGetProperty("error", out _) ||
            query.Id.HasValue && response.TryGetProperty("id", out var id) && id.GetInt64() != query.Id))
        {
            throw new InvalidDataException();
        }
        var data = Project(response, "", 0) ?? throw new InvalidDataException();
        var coverage = data switch
        {
            JsonArray { Count: 0 } => "Подтверждён пустой список",
            JsonObject { Count: 0 } => throw new InvalidDataException(),
            _ when query.Kind is "tests" or "presets" or "archive" => "Только запрошенная страница. Полнота архива не подтверждена.",
            _ => "Разрешённые поля ответа. Совпадение условий локального расчёта не подтверждено.",
        };
        return new("Veles MCP · " + query.Operation().Name, query.Kind, query.Page, DateTimeOffset.UtcNow,
            StrategySearch.Digest(data), data, coverage);
    }

    private static JsonNode? Project(JsonElement item, string field, int depth)
    {
        if (depth > 16)
        {
            throw new InvalidDataException();
        }
        if (item.ValueKind == JsonValueKind.Array)
        {
            var array = new JsonArray();
            foreach (var member in item.EnumerateArray())
            {
                if (Project(member, field, depth + 1) is { } value)
                {
                    array.Add(value);
                }
            }
            return item.GetArrayLength() > 0 && array.Count == 0 ? null : array;
        }
        if (item.ValueKind == JsonValueKind.Object)
        {
            var result = new JsonObject();
            var complete = !item.TryGetProperty("status", out var status) ||
                status.GetString() is "FINISHED" or "COMPLETED";
            foreach (var property in item.EnumerateObject())
            {
                if (property.Name is not ("items" or "content" or "results" or "data" or "finished" or "running" or
                    "backtests" or "statistics" or "settings" or "dcaSettings" or "gridSettings" or "id" or "symbol" or
                    "pair" or "exchange" or "algorithm" or "status" or "from" or "to" or "start" or "end" or "type" or
                    "intervals" or "conditions" or "conditionGroups" or "left" or "right" or "indicator" or "signal" or
                    "method" or "operator" or "timeFrame" or "length" or "shift" or "value" or "leverage" or "version" or
                    "takeProfit" or "stopLoss" or "offset" or "percent" or "accuracy" or "commission" or "fees" or
                    "profit" or "netProfit" or "roi" or "drawdown" or "dealsCount" or "totalPages" or "page" or "size" or
                    "key" or "interval" or "signals" or "presets" or "templates" or "exchanges" or "currency"))
                {
                    continue;
                }
                if (!complete && property.Name is "results" or "statistics" or "profit" or "netProfit" or "roi" or "drawdown" or "dealsCount")
                {
                    continue;
                }
                if (Project(property.Value, property.Name, depth + 1) is { } value)
                {
                    result.Add(property.Name, value);
                }
            }
            return result.Count == 0 ? null : result;
        }
        if (item.ValueKind == JsonValueKind.Number && item.TryGetDecimal(out var number))
        {
            return JsonValue.Create(number);
        }
        if (item.ValueKind == JsonValueKind.String && field is not ("id" or "items" or "content" or "data" or "results") &&
            item.GetString() is { } text && Regex.IsMatch(text, @"\A[A-Z0-9_./:+-]{1,48}\z"))
        {
            return JsonValue.Create(text);
        }
        return null;
    }
}
