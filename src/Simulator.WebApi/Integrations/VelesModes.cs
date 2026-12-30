using System.Text.Json;

namespace Simulator.WebApi.Integrations;

// Используется только опубликованная схема. Запрос расчёта сетки не входит в список чтений.
internal static class VelesModes
{
    private static IEnumerable<JsonElement> Choices(JsonElement field)
    {
        foreach (var keyword in new[] { "oneOf", "anyOf" })
        {
            if (field.TryGetProperty(keyword, out var variants))
            {
                return variants.EnumerateArray().Where(v => !v.TryGetProperty("type", out var type) ||
                    type.ValueKind != JsonValueKind.String || type.GetString() != "null");
            }
        }
        return [field];
    }

    private static string? Type(JsonElement field)
    {
        if (!field.TryGetProperty("type", out var type))
        {
            return null;
        }
        return type.ValueKind == JsonValueKind.Array
            ? type.EnumerateArray().Select(e => e.GetString()).Where(t => t != "null").SingleOrDefault()
            : type.GetString();
    }

    internal static VelesLimit? Numeric(JsonElement field, string path, string unit)
    {
        var shape = Choices(field).Single();
        var type = Type(shape);
        if (type is not ("number" or "integer") || unit == "count" && type != "integer" ||
            shape.TryGetProperty("unit", out var declared) && declared.GetString() != unit ||
            shape.TryGetProperty("enum", out _) || shape.TryGetProperty("const", out _))
        {
            return null;
        }
        decimal? Limit(string key) => shape.TryGetProperty(key, out var value) ? value.GetDecimal() : null;
        return new(path, unit, type == "integer", Limit("minimum"), Limit("maximum"), Limit("multipleOf"),
            Limit("exclusiveMinimum"), Limit("exclusiveMaximum"));
    }

    internal static VelesLimit[] Parse(JsonElement schema)
    {
        var fields = schema.GetProperty("properties").GetProperty("request").GetProperty("properties");
        var result = new List<VelesLimit>();
        foreach (var (key, kind, parameter, path) in new[]
        {
            ("settings", "SIMPLE", "orders", "SIMPLE"), ("settings", "CUSTOM", "orders", "CUSTOM"),
            ("settings", "SIGNAL", "orders", "SIGNAL"), ("profit", "SINGLE", "percent", "profit.SINGLE"),
            ("profit", "MULTIPLE", "orders", "profit.MULTIPLE"), ("profit", "SIGNAL", "checkPnl", "profit.SIGNAL"),
            ("stopLoss", "", "indent", "stopLoss.indent"),
        })
        {
            if (!fields.TryGetProperty(key, out var section))
            {
                continue;
            }
            foreach (var item in Choices(section))
            {
                if (!item.TryGetProperty("properties", out var props) || !props.TryGetProperty(parameter, out var value) ||
                    kind != "" && (!props.TryGetProperty("type", out var type) ||
                        !(type.TryGetProperty("const", out var single) && single.GetString() == kind ||
                          type.TryGetProperty("enum", out var types) && types.EnumerateArray().Any(v => v.GetString() == kind))))
                {
                    continue;
                }
                if (parameter == "orders" && kind != "SIMPLE")
                {
                    var orders = Choices(value).Single();
                    if (Type(orders) == "array" && orders.TryGetProperty("items", out var definition) &&
                        definition.TryGetProperty("properties", out var order) &&
                        order.TryGetProperty("indent", out var indent) && order.TryGetProperty("volume", out var volume) &&
                        Numeric(indent, path + ".indent", "percent") is { } distance &&
                        Numeric(volume, path + ".volume", "percent") is { } weight)
                    {
                        result.Add(new(path, "count", true,
                            orders.TryGetProperty("minItems", out var min) ? min.GetInt32() : null,
                            orders.TryGetProperty("maxItems", out var max) ? max.GetInt32() : null));
                        result.Add(distance);
                        result.Add(weight);
                    }
                }
                else if (Numeric(value, path, parameter == "orders" ? "count" : "percent") is { } limit)
                {
                    result.Add(limit);
                }
            }
        }
        if (result.Select(r => r.Field).Distinct().Count() != result.Count ||
            !result.Any(r => r.Field == "stopLoss.indent") || !result.Any(r => r.Field.StartsWith("profit.", StringComparison.Ordinal)) ||
            !result.Any(r => r.Field is "SIMPLE" or "CUSTOM" or "SIGNAL"))
        {
            throw new InvalidDataException();
        }
        return result.ToArray();
    }
}
