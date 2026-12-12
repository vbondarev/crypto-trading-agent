using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;

namespace Analytics;

public static class Indicators
{
    private static readonly CultureInfo invariant = CultureInfo.InvariantCulture;

    private sealed record Candle(long Start, double High, double Low, double Close, double Volume);

    public static JsonObject Read(byte[] data, params string[] args)
    {
        string? interval = null, cutoff = null;
        bool latest = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--interval" when i + 1 < args.Length: interval = args[++i]; break;
                case "--as-of" when i + 1 < args.Length: cutoff = args[++i]; break;
                case "--require-latest": latest = true; break;
                default: throw new ArgumentException("Unknown or incomplete indicator option.");
            }
        }
        if (cutoff is null || !Regex.IsMatch(cutoff,
            @"\A[0-9]{4}-[0-9]{2}-[0-9]{2}[T ][0-9]{2}:[0-9]{2}(?::[0-9]{2}(?:[.,][0-9]+)?)?(?:Z|[+-][0-9]{2}:?[0-9]{2})\z"))
            throw new ArgumentException("Expected an ISO date and time with a timezone");
        // Preserve the original microsecond cutoff even when the input has sub-microsecond precision.
        cutoff = Regex.Replace(cutoff.Replace(',', '.'), @"(\.[0-9]{6})[0-9]+", "$1");
        if (!DateTimeOffset.TryParse(cutoff, invariant, DateTimeStyles.AdjustToUniversal, out var end))
            throw new ArgumentException("Invalid cutoff");
        long duration = 60000L * (interval switch
        {
            "15m" => 15, "1h" => 60, "4h" => 240, "1d" => 1440, "1w" => 10080,
            _ => throw new ArgumentException("Invalid interval"),
        });
        long origin = interval == "1w" ? 4 * 86400000L : 0;
        using var parser = new TextFieldParser(new MemoryStream(data), new UTF8Encoding(false, true));
        parser.SetDelimiters(",");
        var header = parser.ReadFields() ?? throw new InvalidDataException("Missing header");
        string[] columns = ["start_ms", "open", "high", "low", "close", "volume_base"];
        var indices = columns.Select(name => Array.IndexOf(header, name)).ToArray();
        if (indices.Contains(-1) || header.Distinct().Count() != header.Length)
            throw new InvalidDataException("Missing or repeated column");
        List<Candle> rows = [];
        while (!parser.EndOfData)
        {
            var row = parser.ReadFields();
            if (row is null || row.Length <= indices.Max())
                throw new InvalidDataException("Invalid row");
            double Value(int i) => double.Parse(row[indices[i]], NumberStyles.Float, invariant);
            long start = long.Parse(row[indices[0]], invariant);
            var open = Value(1);
            var bar = new Candle(start, Value(2), Value(3), Value(4), Value(5));
            if (!new[] { open, bar.High, bar.Low, bar.Close, bar.Volume }.All(double.IsFinite))
                throw new InvalidDataException("non-finite OHLCV");
            if (bar.Low <= 0 || bar.Low > Math.Min(open, bar.Close) || bar.High < Math.Max(open, bar.Close) || bar.Volume < 0)
                throw new InvalidDataException("Invalid OHLCV bounds");
            if ((start - origin) % duration != 0)
                throw new InvalidDataException("Invalid candle alignment");
            if (DateTimeOffset.FromUnixTimeMilliseconds(checked(start + duration)) >= end)
                throw new InvalidDataException("candle close must precede the cutoff");
            rows.Add(bar);
        }
        if (rows.Count == 0)
            throw new InvalidDataException("CSV contains no candles");
        rows.Sort((a, b) => a.Start.CompareTo(b.Start));
        for (int i = 1; i < rows.Count; i++)
            if (rows[i].Start - rows[i - 1].Start != duration)
                throw new InvalidDataException("Gap or duplicate");
        long last = rows[^1].Start + duration;
        if (latest && end.AddTicks(-1).ToUnixTimeMilliseconds() - last >= duration)
            throw new InvalidDataException($"expected close {Utc(last + (end.AddTicks(-1).ToUnixTimeMilliseconds() - last) / duration * duration)}, last CSV close {Utc(last)}");
        var result = Calculate(rows);
        result["interval"] = interval;
        result["as_of_utc"] = end.ToString(end.Millisecond == 0 && end.Microsecond == 0
            ? "yyyy-MM-dd'T'HH:mm:sszzz" : "yyyy-MM-dd'T'HH:mm:ss.ffffffzzz", invariant);
        result["candle_count"] = rows.Count;
        result["first_open_utc"] = Utc(rows[0].Start);
        result["last_close_utc"] = Utc(last);
        result["input_sha256"] = Convert.ToHexStringLower(SHA256.HashData(data));
        return result;
    }

    private static string Utc(long value) => DateTimeOffset.FromUnixTimeMilliseconds(value)
        .ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", invariant);

    private static double? Smooth(double[] values, int length, double weight)
    {
        if (values.Length < length)
            return null;
        double mean = values.Take(length).Average();
        foreach (var value in values.AsSpan(length))
            mean += weight * (value - mean);
        return mean;
    }

    private static JsonObject Calculate(List<Candle> bars)
    {
        var close = bars.Select(b => b.Close).ToArray();
        var changes = close.Skip(1).Select((x, i) => x - close[i]).ToArray();
        var gain = Smooth(changes.Select(x => Math.Max(x, 0)).ToArray(), 14, 1d / 14);
        var loss = Smooth(changes.Select(x => Math.Max(-x, 0)).ToArray(), 14, 1d / 14);
        var ranges = bars.Select((b, i) => i == 0 ? b.High - b.Low :
            Math.Max(b.High, close[i - 1]) - Math.Min(b.Low, close[i - 1])).ToArray();
        var atr = Smooth(ranges, 14, 1d / 14);
        var volumes = bars.SkipLast(1).TakeLast(20).Select(b => b.Volume).Order().ToArray();
        var median = volumes.Length == 20 ? (volumes[9] + volumes[10]) / 2 : 0;
        return new JsonObject
        {
            ["close"] = close[^1],
            ["ema20"] = Smooth(close, 20, 2d / 21),
            ["ema50"] = Smooth(close, 50, 2d / 51),
            ["rsi14"] = gain + loss == 0 ? 50 : 100 * (gain / (gain + loss)),
            ["atr14"] = atr,
            ["atr14_pct"] = atr / close[^1] * 100,
            ["rvol20"] = median > 0 ? bars[^1].Volume / median : null,
        };
    }
}
