using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Analytics.Commands;

public static class Parameters
{
    private static readonly IComparer<string> CodePointOrder = Comparer<string>.Create((left, right) =>
        Encoding.UTF8.GetBytes(left).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(right)));

    public static string Digest(JsonNode parameters) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Key(parameters))));

    // Сохраняем компактный UTF-8. Экранирование всех символов вне основной плоскости изменит существующие идентификаторы заявок.
    private static string Key(JsonNode? value) => value switch
    {
        null => "null",
        JsonObject obj => "{" + string.Join(',', obj.OrderBy(x => x.Key, CodePointOrder)
            .Select(pair => Quote(pair.Key) + ":" + Key(pair.Value))) + "}",
        JsonArray array => "[" + string.Join(',', array.Select(Key)) + "]",
        _ when value.GetValueKind() == JsonValueKind.String => Quote(value.GetValue<string>()),
        _ => value.ToJsonString(),
    };

    private static string Quote(string value)
    {
        var result = new StringBuilder("\"");
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '"': result.Append("\\\""); break;
                case '\\': result.Append("\\\\"); break;
                case '\b': result.Append("\\b"); break;
                case '\f': result.Append("\\f"); break;
                case '\n': result.Append("\\n"); break;
                case '\r': result.Append("\\r"); break;
                case '\t': result.Append("\\t"); break;
                case < ' ': result.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture)); break;
                default: result.Append(ch); break;
            }
        }
        return result.Append('"').ToString();
    }

    public static JsonObject Normalize(string stage, JsonObject parameters)
    {
        if (parameters.Count == 0 || stage is not ("entry" or "grid" or "exit"))
        {
            throw new ArgumentException("Expected a stage and its parameters");
        }

        var result = parameters.DeepClone().AsObject();
        if (stage == "exit")
        {
            var take = result["take_profit"]?.AsObject() ?? throw new JsonException("Missing take_profit");
            var mode = take["mode"]?.GetValue<string>() ?? throw new JsonException("Missing mode");
            if (mode is "SIMPLE" or "CUSTOM")
            {
                take.TryAdd("price_reference", "POSITION_AVERAGE");
            }

            if (mode == "SIMPLE")
            {
                Alias(take, "profit_fraction", "offset_fraction");
            }

            if (mode == "CUSTOM")
            {
                foreach (var order in take["orders"]?.AsArray() ?? throw new JsonException("Missing orders"))
                {
                    Alias(order?.AsObject() ?? throw new JsonException(), "profit_fraction", "offset_fraction");
                }
            }

            if (mode == "SIGNAL")
            {
                take.TryAdd("minimum_pnl_fraction", null);
            }

            if (!result.ContainsKey("early_stop") || Key(result["early_stop"]) == "false")
            {
                result["early_stop"] = null;
            }

            result["break_even"] ??= false;
            if (result["break_even"] is JsonObject protection)
            {
                Alias(protection, "basis", "price_reference");
                Alias(protection, "deviation_fraction", "offset_fraction");
            }
        }
        return Sort(result)!.AsObject();
    }

    private static void Alias(JsonObject obj, string old, string field)
    {
        if (!obj.Remove(old, out var value))
        {
            return;
        }

        if (obj.TryGetPropertyValue(field, out var other) && !JsonNode.DeepEquals(Sort(other, field), Sort(value, field)))
        {
            throw new ArgumentException($"Conflicting fields {field} and {old}");
        }

        obj[field] = value;
    }

    // Смещаем десятичный разделитель в тексте, чтобы малые проценты не округлялись до нуля.
    private static string Fraction(string input)
    {
        var match = System.Text.RegularExpressions.Regex.Match(input,
            @"\A([+-]?)([0-9]*)(?:\.([0-9]*))?(?:[eE]([+-]?[0-9]+))?(%?)\z");
        var whole = match.Groups[2].Value;
        var digits = whole + match.Groups[3].Value;
        if (!match.Success || digits.Length == 0)
        {
            throw new FormatException("Invalid fraction");
        }

        var exponent = match.Groups[4].Success ? int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture) : 0;
        if (exponent is < -100000 or > 100000)
        {
            throw new FormatException("Fraction exponent out of range");
        }

        var point = whole.Length + exponent - (input.EndsWith('%') ? 2 : 0);
        var left = point <= 0 ? "" : digits.PadRight(point, '0')[..point].TrimStart('0');
        var right = point >= digits.Length ? "" : (new string('0', Math.Max(0, -point)) + digits[Math.Max(0, point)..]).TrimEnd('0');
        if (left.Length == 0 && right.Length == 0)
        {
            return "0";
        }

        return (input.StartsWith('-') ? "-" : "") + (left.Length == 0 ? "0" : left) + (right.Length == 0 ? "" : "." + right);
    }

    private static JsonNode? Sort(JsonNode? node, string key = "")
    {
        if (node is null)
        {
            return null;
        }

        if (key.EndsWith("_fraction", StringComparison.Ordinal))
        {
            var text = node.ToString().Trim();
            if (node.GetValueKind() == JsonValueKind.Number && text.IndexOfAny(['.', 'e', 'E']) >= 0)
            {
                text = double.Parse(text, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture);
            }

            return Fraction(text);
        }
        if (node is JsonArray array)
        {
            return new JsonArray(array.Select(n => Sort(n)).ToArray());
        }

        if (node is not JsonObject obj)
        {
            if (node.GetValueKind() != JsonValueKind.Number)
            {
                return node.DeepClone();
            }

            var raw = Key(node);
            if (raw.IndexOfAny(['.', 'e', 'E']) < 0)
            {
                return raw == "-0" ? JsonValue.Create(0) : node.DeepClone();
            }

            var value = double.Parse(raw, CultureInfo.InvariantCulture);
            if (!double.IsFinite(value))
            {
                throw new JsonException("Non-finite number");
            }

            if (double.IsInteger(value))
            {
                return JsonNode.Parse(new System.Numerics.BigInteger(value).ToString(CultureInfo.InvariantCulture));
            }

            return JsonNode.Parse(value.ToString("R", CultureInfo.InvariantCulture).ToLowerInvariant());
        }

        JsonObject sorted = [];
        foreach (var pair in obj.OrderBy(p => p.Key, CodePointOrder))
        {
            sorted[pair.Key] = Sort(pair.Value, pair.Key);
        }

        if (sorted["logic"]?.ToString() == "AND" && sorted["conditions"] is JsonArray conditions)
        {
            sorted["conditions"] = Ordered(conditions);
        }

        if (sorted["logic"]?.ToString() == "OR_OF_AND" && sorted["groups"] is JsonArray groups)
        {
            var ordered = groups.Select(g => Ordered(g?.AsArray() ?? throw new JsonException())).ToArray();
            if (sorted.ContainsKey("group_schedules"))
            {
                if (sorted["group_schedules"] is not JsonArray schedules || schedules.Count != ordered.Length)
                {
                    throw new ArgumentException("Supply one schedule per filter group");
                }

                var pairs = ordered.Select((group, i) => new JsonArray(group, schedules[i]?.DeepClone()))
                    .OrderBy(Key, CodePointOrder).ToArray();
                sorted["groups"] = new JsonArray(pairs.Select(p => p[0]?.DeepClone()).ToArray());
                sorted["group_schedules"] = new JsonArray(pairs.Select(p => p[1]?.DeepClone()).ToArray());
            }
            else
            {
                sorted["groups"] = new JsonArray(ordered.OrderBy(Key, CodePointOrder).ToArray());
            }
        }
        return sorted;
    }

    private static JsonArray Ordered(JsonArray items) =>
        new(items.OrderBy(Key, CodePointOrder).Select(item => item?.DeepClone()).ToArray());
}
