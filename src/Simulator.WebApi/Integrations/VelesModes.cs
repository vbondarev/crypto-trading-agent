using System.Text.Json;

namespace Simulator.WebApi.Integrations;

// Используется только опубликованная схема. Запрос расчёта сетки не входит в список чтений.
internal static class VelesModes
{
    internal static string[] Parse(JsonElement schema)
    {
        static IEnumerable<JsonElement> Choices(JsonElement field)
        {
            foreach (var keyword in new[] { "oneOf", "anyOf" })
            {
                if (field.TryGetProperty(keyword, out var variants))
                {
                    return variants.EnumerateArray().Where(v => v.TryGetProperty("properties", out _));
                }
            }
            return [field];
        }

        static bool Supports(JsonElement fields, string key, string kind, string required)
        {
            return fields.TryGetProperty(key, out var field) && Choices(field).Any(item =>
            {
                if (!item.TryGetProperty("properties", out var props) || !props.TryGetProperty(required, out _) ||
                    !props.TryGetProperty("type", out var type))
                {
                    return false;
                }
                return type.TryGetProperty("const", out var value) && value.GetString() == kind ||
                    type.TryGetProperty("enum", out var values) && values.EnumerateArray().Any(v => v.GetString() == kind);
            });
        }

        var fields = schema.GetProperty("properties").GetProperty("request").GetProperty("properties");
        var result = new List<string>();
        foreach (var mode in new[] { "SIMPLE", "CUSTOM", "SIGNAL" })
        {
            if (Supports(fields, "settings", mode, "orders"))
            {
                result.Add(mode);
            }
        }
        foreach (var (kind, parameter) in new[] { ("SINGLE", "percent"), ("MULTIPLE", "orders"), ("SIGNAL", "checkPnl") })
        {
            if (Supports(fields, "profit", kind, parameter))
            {
                result.Add("profit." + kind);
            }
        }
        if (fields.TryGetProperty("stopLoss", out var stop) && Choices(stop).Any(s =>
            s.TryGetProperty("properties", out var p) && p.TryGetProperty("indent", out _)))
        {
            result.Add("stopLoss.indent");
        }
        if (!result.Contains("stopLoss.indent") || !result.Any(x => x.StartsWith("profit.", StringComparison.Ordinal)) ||
            !result.Any(x => x is "SIMPLE" or "CUSTOM" or "SIGNAL"))
        {
            throw new InvalidDataException();
        }
        return result.ToArray();
    }
}
