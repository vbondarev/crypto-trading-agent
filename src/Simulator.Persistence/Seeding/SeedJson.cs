using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Simulator.Persistence.Seeding;

internal static class SeedJson
{
    // row_key хранится как текст JSONB-массива, включая пробелы и неэкранированный Unicode.
    internal static string Key(SeedTable table, JsonObject row) =>
        "[" + string.Join(", ", table.Keys.Select(name => KeyPart(row[name]!))) + "]";

    private static string KeyPart(JsonNode node)
    {
        if (node.GetValueKind() != JsonValueKind.String)
        {
            return node.ToJsonString();
        }
        var result = new StringBuilder("\"");
        foreach (var c in node.GetValue<string>())
        {
            switch (c)
            {
                case '"': result.Append("\\\""); break;
                case '\\': result.Append("\\\\"); break;
                case '\b': result.Append("\\b"); break;
                case '\f': result.Append("\\f"); break;
                case '\n': result.Append("\\n"); break;
                case '\r': result.Append("\\r"); break;
                case '\t': result.Append("\\t"); break;
                case < ' ': result.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture)); break;
                default: result.Append(c); break;
            }
        }
        return result.Append('"').ToString();
    }

    internal static JsonObject Incoming(string table, JsonElement source)
    {
        ValidateJsonb(source);
        var row = JsonObject.Create(source)!;
        // Прежний эталон содержит null на месте серверных полей. В физическую запись они не входят.
        switch (table)
        {
            case "news_channels":
                row["revision"] = null;
                if (row["checked_at"] is { } time)
                {
                    row["checked_at"] = Format(Time(time.GetValue<string>()));
                }
                break;
            case "project_sources":
                row["last_success"] = null;
                break;
            case "news_directory":
                row["generation"] = null;
                row["storage_id"] = null;
                break;
        }
        return row;
    }

    // До отбора ручных правок проверяем и те значения, которые не попадут в запись.
    private static void ValidateJsonb(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                {
                    ValidateText(property.Name);
                    ValidateJsonb(property.Value);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                {
                    ValidateJsonb(item);
                }
                break;
            case JsonValueKind.String:
                ValidateText(value.GetString()!);
                break;
            case JsonValueKind.Number:
                ValidateNumber(value.GetRawText().AsSpan());
                break;
        }
    }

    private static void ValidateText(string text)
    {
        if (text.Contains('\0'))
        {
            throw new InvalidDataException("Null character in seed JSON");
        }
    }

    // jsonb хранит числа как numeric. Учитываем и нули после десятичной точки.
    private static void ValidateNumber(ReadOnlySpan<char> number)
    {
        number = number.TrimStart('-');
        var e = number.IndexOfAny('e', 'E');
        var exponent = 0;
        if (e >= 0)
        {
            if (!int.TryParse(number[(e + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent)
                || exponent is > int.MaxValue / 2 or < -int.MaxValue / 2)
            {
                throw new InvalidDataException("Invalid seed numeric exponent");
            }
            number = number[..e];
        }
        var point = number.IndexOf('.');
        var fraction = point < 0 ? 0 : number.Length - point - 1;
        var first = number.IndexOfAnyExcept('0', '.');
        var integer = point < 0 ? number.Length : point;
        if (fraction - (long)exponent > 16383 ||
            first >= 0 && integer - first + (first > point && point >= 0 ? 1 : 0) + (long)exponent > 131072)
        {
            throw new InvalidDataException("Seed number exceeds numeric range");
        }
    }

    internal static string Format(DateTime utc) =>
        utc.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFF'+00:00'", CultureInfo.InvariantCulture);

    // PostgreSQL округляет дробную часть секунды до микросекунд до применения смещения.
    internal static DateTime Time(string value)
    {
        var point = value.IndexOf('.');
        var micros = 0L;
        if (point >= 0)
        {
            var end = point + 1;
            while (end < value.Length && char.IsAsciiDigit(value[end]))
            {
                end++;
            }
            var fraction = double.Parse(value.AsSpan(point, end - point), CultureInfo.InvariantCulture);
            micros = (long)Math.Round(fraction * 1_000_000);
            value = value.Remove(point, end - point);
        }
        return DateTimeOffset.Parse(value, CultureInfo.InvariantCulture).UtcDateTime.AddTicks(micros * 10);
    }
}
