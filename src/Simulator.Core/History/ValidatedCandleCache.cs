using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Simulator.Core.Replay;

namespace Simulator.Core.History;

internal sealed record ValidatedCandleRows(HistoryBar[] Trade, Candle[] Mark);

internal static class ValidatedCandleCache
{
    private static ReadOnlySpan<byte> Magic => "SIMBARS2"u8;
    private const int HeaderSize = 48;
    private const int PayloadWidth = 96;
    private const int DigestSize = 32;

    internal static byte[] Key(JsonElement market, string[][] hashes)
    {
        var json = new StringBuilder("[");
        AppendJson(json, market);
        json.Append(',');
        AppendJson(json, JsonSerializer.SerializeToElement(hashes));
        json.Append(']');
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        digest.AppendData(Magic);
        digest.AppendData(Encoding.ASCII.GetBytes(json.ToString()));
        return digest.GetHashAndReset();
    }

    // The wire key uses the original sorted, compact, ASCII JSON, including extra market metadata.
    private static void AppendJson(StringBuilder json, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (var field in value.EnumerateObject())
                {
                    fields[field.Name] = field.Value;
                }

                var names = fields.Keys.OrderBy(name => Encoding.UTF8.GetBytes(name), Comparer<byte[]>.Create(
                    (left, right) => left.AsSpan().SequenceCompareTo(right)));
                json.Append('{');
                var first = true;
                foreach (var name in names)
                {
                    if (!first)
                    {
                        json.Append(',');
                    }

                    first = false;
                    AppendString(json, name);
                    json.Append(':');
                    AppendJson(json, fields[name]);
                }
                json.Append('}');
                break;
            case JsonValueKind.Array:
                json.Append('[');
                var separator = "";
                foreach (var item in value.EnumerateArray())
                {
                    json.Append(separator);
                    AppendJson(json, item);
                    separator = ",";
                }
                json.Append(']');
                break;
            case JsonValueKind.String:
                AppendString(json, value.GetString()!);
                break;
            case JsonValueKind.Number:
                json.Append(CanonicalNumber(value));
                break;
            default:
                json.Append(value.GetRawText());
                break;
        }
    }

    private static string CanonicalNumber(JsonElement value)
    {
        var raw = value.GetRawText();
        if (raw.IndexOfAny(['.', 'e', 'E']) < 0)
        {
            return raw == "-0" ? "0" : raw;
        }

        var number = value.GetDouble();
        if (!double.IsFinite(number))
        {
            return number < 0 ? "-Infinity" : "Infinity";
        }

        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        // The reference switches to scientific notation below 1e-4 or at 1e16.
        var magnitude = Math.Abs(number);
        var formatted = number.ToString("R", invariant).ToLowerInvariant();
        if (magnitude != 0 && (magnitude < 0.0001 || magnitude >= 1e16))
        {
            var scientific = formatted.Split('e');
            if (scientific.Length == 2)
            {
                return formatted;
            }

            var digits = magnitude.ToString("R", invariant);
            var point = digits.IndexOf('.');
            if (point < 0)
            {
                point = digits.Length;
            }

            digits = digits.Replace(".", "");
            var leading = digits.Length - digits.TrimStart('0').Length;
            var exponent = point - leading - 1;
            var significant = digits[leading..].TrimEnd('0');
            var mantissa = significant.Length == 1 ? significant : significant.Insert(1, ".");
            return (number < 0 ? "-" : "") + mantissa + "e" + exponent.ToString("+00;-00", invariant);
        }
        return formatted.Contains('.') ? formatted : formatted + ".0";
    }

    private static void AppendString(StringBuilder json, string value)
    {
        json.Append('"');
        foreach (var c in value)
        {
            var escaped = c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\b' => "\\b",
                '\f' => "\\f",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                < ' ' or >= '\u007f' => "\\u" + ((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture),
                _ => null,
            };
            if (escaped is null)
            {
                json.Append(c);
            }
            else
            {
                json.Append(escaped);
            }
        }
        json.Append('"');
    }

    internal static ValidatedCandleRows? Read(string path, byte[] key)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        if (bytes.Length < HeaderSize + DigestSize || !bytes.AsSpan(0, 8).SequenceEqual(Magic)
            || !bytes.AsSpan(8, DigestSize).SequenceEqual(key))
        {
            return null;
        }

        var count = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(40, 8));
        if (count == 0 || count > (ulong)(bytes.Length - HeaderSize - DigestSize) / PayloadWidth
            || HeaderSize + (long)count * PayloadWidth + DigestSize != bytes.Length)
        {
            return null;
        }

        if (!SHA256.HashData(bytes.AsSpan(0, bytes.Length - DigestSize)).AsSpan().SequenceEqual(bytes.AsSpan(bytes.Length - DigestSize)))
        {
            return null;
        }

        using var reader = new BinaryReader(new MemoryStream(bytes, writable: false));
        reader.BaseStream.Position = HeaderSize;
        var trade = new HistoryBar[(int)count];
        var mark = new Candle[(int)count];
        for (var i = 0; i < trade.Length; i++)
        {
            trade[i] = new(ReadCandle(reader), reader.ReadDouble(), reader.ReadDouble());
        }

        for (var i = 0; i < mark.Length; i++)
        {
            mark[i] = ReadCandle(reader);
        }

        return new(trade, mark);
    }

    internal static void Write(string path, byte[] key, ValidatedCandleRows rows)
    {
        var directory = Path.GetDirectoryName(path)!;
        var temporary = Path.Combine(directory, Path.GetRandomFileName() + ".tmp");
        var ownsTemporary = false;
        try
        {
            var bytes = new byte[checked(HeaderSize + rows.Trade.Length * PayloadWidth + DigestSize)];
            using (var writer = new BinaryWriter(new MemoryStream(bytes, writable: true)))
            {
                writer.Write(Magic);
                writer.Write(key);
                writer.Write((ulong)rows.Trade.Length);
                foreach (var bar in rows.Trade)
                {
                    WriteCandle(writer, bar.Prices);
                    writer.Write(bar.Volume);
                    writer.Write(bar.Turnover);
                }
                foreach (var candle in rows.Mark)
                {
                    WriteCandle(writer, candle);
                }
            }
            SHA256.HashData(bytes.AsSpan(0, bytes.Length - DigestSize), bytes.AsSpan(bytes.Length - DigestSize));
            Directory.CreateDirectory(directory);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporary = true;
                stream.Write(bytes);
            }
            File.Move(temporary, path, overwrite: true);
            ownsTemporary = false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or OverflowException)
        {
            // Cache writes are optional after all source files and the window have been checked.
        }
        finally
        {
            if (ownsTemporary)
            {
                try { File.Delete(temporary); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static Candle ReadCandle(BinaryReader reader) =>
        new(reader.ReadInt64(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble());

    private static void WriteCandle(BinaryWriter writer, Candle candle)
    {
        writer.Write(candle.StartMs);
        writer.Write(candle.Open);
        writer.Write(candle.High);
        writer.Write(candle.Low);
        writer.Write(candle.Close);
    }
}
