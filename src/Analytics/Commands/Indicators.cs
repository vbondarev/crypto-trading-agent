using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;
using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;

namespace Analytics.Commands;

public static class Indicators
{
    private static readonly CultureInfo invariant = CultureInfo.InvariantCulture;

    public static JsonObject Read(byte[] data, params string[] args)
    {
        string? interval = null, cutoff = null;
        var latest = false;
        for (var i = 0; i < args.Length; i++)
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
        {
            throw new ArgumentException("Expected an ISO date and time with a timezone");
        }
        // Preserve the original microsecond cutoff even when the input has sub-microsecond precision.
        cutoff = Regex.Replace(cutoff.Replace(',', '.'), @"(\.[0-9]{6})[0-9]+", "$1");
        if (!DateTimeOffset.TryParse(cutoff, invariant, DateTimeStyles.AdjustToUniversal, out var end))
        {
            throw new ArgumentException("Invalid cutoff");
        }

        var minutes = interval switch
        {
            "15m" => 15, "1h" => 60, "4h" => 240, "1d" => 1440, "1w" => 10080,
            _ => throw new ArgumentException("Invalid interval"),
        };
        var duration = 60000L * minutes;
        using var parser = new TextFieldParser(new MemoryStream(data), new UTF8Encoding(false, true));
        parser.SetDelimiters(",");
        var header = parser.ReadFields() ?? throw new InvalidDataException("Missing header");
        string[] columns = ["start_ms", "open", "high", "low", "close", "volume_base"];
        var indices = columns.Select(name => Array.IndexOf(header, name)).ToArray();
        if (indices.Contains(-1) || header.Distinct().Count() != header.Length)
        {
            throw new InvalidDataException("Missing or repeated column");
        }

        List<HistoryBar> rows = [];
        while (!parser.EndOfData)
        {
            var row = parser.ReadFields();
            if (row is null || row.Length <= indices.Max())
            {
                throw new InvalidDataException("Invalid row");
            }

            double Value(int i) => double.Parse(row[indices[i]], NumberStyles.Float, invariant);
            var start = long.Parse(row[indices[0]], invariant);
            var open = Value(1);
            var bar = new Candle(start, open, Value(2), Value(3), Value(4));
            var volume = Value(5);
            if (!new[] { open, bar.High, bar.Low, bar.Close, volume }.All(double.IsFinite))
            {
                throw new InvalidDataException("non-finite OHLCV");
            }

            if (bar.Low <= 0 || bar.Low > Math.Min(open, bar.Close) || bar.High < Math.Max(open, bar.Close) || volume < 0)
            {
                throw new InvalidDataException("Invalid OHLCV bounds");
            }

            if (!ClosedSeries.IsCandleStart(start, minutes))
            {
                throw new InvalidDataException("Invalid candle alignment");
            }

            if (DateTimeOffset.FromUnixTimeMilliseconds(checked(start + duration)) >= end)
            {
                throw new InvalidDataException("candle close must precede the cutoff");
            }

            rows.Add(new HistoryBar(bar, volume));
        }
        if (rows.Count == 0)
        {
            throw new InvalidDataException("CSV contains no candles");
        }

        rows.Sort((a, b) => a.Prices.StartMs.CompareTo(b.Prices.StartMs));
        for (var i = 1; i < rows.Count; i++)
        {
            if (rows[i].Prices.StartMs - rows[i - 1].Prices.StartMs != duration)
            {
                throw new InvalidDataException("Gap or duplicate");
            }
        }

        var last = rows[^1].Prices.StartMs + duration;
        if (latest && end.AddTicks(-1).ToUnixTimeMilliseconds() - last >= duration)
        {
            throw new InvalidDataException($"expected close {Utc(last + (end.AddTicks(-1).ToUnixTimeMilliseconds() - last) / duration * duration)}, last CSV close {Utc(last)}");
        }

        var snapshot = IndicatorSnapshot.Calculate(rows, minutes);
        var result = new JsonObject
        {
            ["close"] = rows[^1].Prices.Close,
            ["ema20"] = snapshot.Ema20,
            ["ema50"] = snapshot.Ema50,
            ["rsi14"] = snapshot.Rsi14,
            ["atr14"] = snapshot.Atr14,
            ["atr14_pct"] = snapshot.Atr14Percent,
            ["rvol20"] = snapshot.RelativeVolume20,
        };
        result["interval"] = interval;
        result["as_of_utc"] = end.ToString(end.Millisecond == 0 && end.Microsecond == 0
            ? "yyyy-MM-dd'T'HH:mm:sszzz" : "yyyy-MM-dd'T'HH:mm:ss.ffffffzzz", invariant);
        result["candle_count"] = rows.Count;
        result["first_open_utc"] = Utc(rows[0].Prices.StartMs);
        result["last_close_utc"] = Utc(last);
        result["input_sha256"] = Convert.ToHexStringLower(SHA256.HashData(data));
        return result;
    }

    private static string Utc(long value) => DateTimeOffset.FromUnixTimeMilliseconds(value)
        .ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", invariant);
}
