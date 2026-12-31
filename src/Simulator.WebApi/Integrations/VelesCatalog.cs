using System.Text.Json;
using System.Text.RegularExpressions;

namespace Simulator.WebApi.Integrations;

internal static class VelesCatalog
{
    internal static VelesSnapshot Parse(string id, string market, JsonElement data, VelesLimit[] modes)
    {
        var format = data.GetProperty("format");
        var operation = format.GetProperty("operation").GetString()!;
        if (!new[] { "OPERATION", "GREATER", "LESS", "CROSS_UP", "CROSS_DOWN" }.All(s => operation.Contains(s, StringComparison.Ordinal)) ||
            !format.GetProperty("conditionGroups").GetString()!.Contains("10 groups of up to 50 conditions", StringComparison.Ordinal) ||
            !format.GetProperty("timeFrame").GetString()!.Contains("minutes, 1-129600", StringComparison.Ordinal) ||
            !format.GetProperty("shift").GetString()!.Contains("0-100", StringComparison.Ordinal) ||
            !format.GetProperty("method").GetString()!.Contains("CLOSE: evaluated on closed candles", StringComparison.Ordinal))
        {
            throw new InvalidDataException("Конфликт формата Veles с локальным отображением.");
        }
        var rules = new SortedDictionary<string, VelesRule>(StringComparer.Ordinal);
        foreach (var entry in data.GetProperty("indicators").EnumerateArray())
        {
            var key = entry.GetProperty("key").GetString();
            if (key is not ("CANDLE" or "RSI" or "EMA" or "MFI"))
            {
                continue;
            }
            var parameters = entry.GetProperty("params");
            if (key == "CANDLE" && parameters.GetProperty("source").GetProperty("type").GetString() == "dictionary")
            {
                var fields = parameters.GetProperty("source").GetProperty("values").EnumerateArray()
                    .Select(x => x.GetString()!).Intersect(["OPEN", "HIGH", "LOW", "CLOSE", "VOLUME"]).Order(StringComparer.Ordinal).ToArray();
                if (fields.Length != 0)
                {
                    rules.Add(key, new(key, 0, 0, fields));
                }
            }
            else if (parameters.TryGetProperty("length", out var length) && length.GetProperty("type").GetString() == "integer" &&
                parameters.EnumerateObject().All(p => p.Name == "length" || p.Name == "source" &&
                    p.Value.GetProperty("default").GetString() == "CLOSE"))
            {
                var min = length.GetProperty("min").GetInt32();
                var max = length.GetProperty("max").GetInt32();
                if (min > 0 && max >= min)
                {
                    rules.Add(key!, new(key!, min, max, ["CLOSE"]));
                }
            }
        }
        var signals = data.GetProperty("signals").EnumerateArray().Select(e => e.GetProperty("key").GetString()!)
            .Where(s => s != null && Regex.IsMatch(s, "^[A-Z0-9_]{1,64}$")).Distinct().Order(StringComparer.Ordinal).ToArray();
        if (rules.Count == 0 || data.TryGetProperty("nextCursor", out var next) && next.ValueKind != JsonValueKind.Null)
        {
            throw new InvalidDataException();
        }
        return VelesSnapshot.Create(id, market, rules.Values.ToArray(), signals, modes);
    }
}
