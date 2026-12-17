using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Analytics.Commands;
using Simulator.Core.Replay;
using Xunit;

namespace Simulator.Core.Tests.Application;

using Indicators = Analytics.Commands.Indicators;

public sealed class AnalyticsTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 16, 0, 0, 0, TimeSpan.Zero);

    private static JsonObject Cases => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Handoffs.json")))!.AsObject();

    public static IEnumerable<object[]> Names => Cases["cases"]!.AsObject().Select(pair => new object[] { pair.Key });

    [Theory]
    [MemberData(nameof(Names))]
    public void Handoffs(string name)
    {
        var data = Cases;
        foreach (var row in data["cases"]![name]!.AsArray())
        {
            var bundle = data["bundles"]![row!["bundle"]!.GetValue<int>()]!.AsObject();
            if (row["schema_errors"] is JsonArray expected)
            {
                var validation = Handoff.Validate(bundle);
                var errors = validation["schema_errors"]!.AsArray();
                if (errors.Count == 0 && validation["issues"]!.AsArray().Any(issue => issue!.ToString() == "SYNTHETIC_READY_PROHIBITED"))
                {
                    foreach (var count in new[] { "30.0", "2147483648" })
                    {
                        var copy = bundle.DeepClone().AsObject();
                        copy["technical_evidence"]!["candles_by_timeframe"]![0]!["count_closed"] = JsonNode.Parse(count);
                        Assert.True(JsonNode.DeepEquals(validation, Handoff.Validate(copy)));
                    }
                }
                if (expected.Count == 0)
                {
                    Assert.Empty(errors);
                }

                foreach (var field in expected)
                {
                    Assert.Contains(errors, error => error!.ToString().StartsWith(field + ":", StringComparison.Ordinal));
                }
            }
            else
            {
                var actual = Handoff.Inspect(bundle, row["options"]?.AsObject());
                Assert.True(JsonNode.DeepEquals(row["inspect_handoff"], actual), $"{row["inspect_handoff"]} vs {actual}");
            }
        }
    }

    private static string Bar(int hour, int price = 100, int volume = 10, int range = 1, int minutes = 60) =>
        $"{Start.AddMinutes(hour * minutes).ToUnixTimeMilliseconds()},,,{price},{price + range},{price - range},{price},{volume},{price * volume}";

    private static byte[] Csv(IEnumerable<string> rows) =>
        Encoding.UTF8.GetBytes("start_ms,start_utc,end_utc,open,high,low,close,volume_base,turnover_quote\n" + string.Join('\n', rows) + "\n");

    private static JsonObject Read(IEnumerable<string> rows) =>
        Indicators.Read(Csv(rows), "--interval", "1h", "--as-of", "2026-11-30T00:00:00Z");

    private static JsonObject Series(IEnumerable<int> prices) => Read(prices.Select((p, i) => Bar(i, p)));

    [Fact]
    public void EmaSeedAndFirstUpdate()
    {
        foreach (var length in new[] { 20, 50 })
        {
            for (var i = 0; i <= 1; i++)
            {
                Assert.Equal(100 + (length - 1) / 2d + i, Series(Enumerable.Range(100, length + i))["ema" + length]!.GetValue<double>());
            }
        }
    }

    [Fact]
    public void RsiSeedFirstUpdateAndFlatSeries()
    {
        static double Rsi(IEnumerable<int> p) => Series(p)["rsi14"]!.GetValue<double>();
        var prices = Enumerable.Range(0, 15).Select(i => 100 + (i / 2) + (2 * (i % 2))).ToArray();
        Assert.Equal(200d / 3, Rsi(prices), 8);
        Assert.Equal(2600d / 43, Rsi([.. prices, 105]), 8);
        Assert.Equal(50, Rsi(Enumerable.Repeat(100, 15)));
        Assert.Equal(100, Rsi(Enumerable.Range(100, 15)));
        Assert.Equal(0, Rsi(Enumerable.Range(101, 15).Reverse()));
    }

    [Fact]
    public void AtrIncludesFirstCandleAndUsesPreviousCloseOnGap()
    {
        var bars = Enumerable.Range(0, 14).Select(i => Bar(i, range: i == 0 ? 10 : 1)).ToList();
        var seed = Read(bars);
        Assert.Equal(46d / 14, seed["atr14"]!.GetValue<double>(), 8);
        Assert.Equal(46d / 14, seed["atr14_pct"]!.GetValue<double>(), 8);
        bars.Add(Bar(14, 106));
        var result = Read(bars);
        Assert.Equal(174d / 49, result["atr14"]!.GetValue<double>(), 8);
        Assert.Equal(174d / 49 / 106 * 100, result["atr14_pct"]!.GetValue<double>(), 8);
    }

    [Fact]
    public void RvolUsesMedianOfPreviousTwentyOnly()
    {
        var series = Enumerable.Range(0, 26).Select(i => Bar(i, volume: i < 5 ? 1000 : i < 15 ? 10 : i < 25 ? 30 : 40));
        Assert.Equal(2, Read(series)["rvol20"]!.GetValue<double>());
        Assert.Null(Read(Enumerable.Range(0, 21).Select(i => Bar(i, volume: i == 20 ? 40 : 0)))["rvol20"]);
    }

    [Fact]
    public void InsufficientHistoryIsReportedPerIndicator()
    {
        var data = Series(Enumerable.Repeat(100, 13));
        Assert.Equal(100, data["close"]!.GetValue<double>());
        foreach (var name in new[] { "ema20", "ema50", "rsi14", "atr14", "atr14_pct", "rvol20" })
        {
            Assert.True(data.ContainsKey(name) && data[name] is null);
        }
    }

    internal static async Task<JsonObject> Command(int exit, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(typeof(Indicators).Assembly.Location);
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30)); }
        finally { if (!process.HasExited)
            {
                process.Kill(true);
            }
        }
        Assert.True(exit < 0 || process.ExitCode == exit, await error);
        var data = JsonNode.Parse(await output)!.AsObject();
        data["exit"] = process.ExitCode;
        return data;
    }

    [Fact]
    public async Task CliOnReversedCollectorCsv()
    {
        Assert.Throws<ArgumentException>(() => Indicators.Read(Csv([Bar(0)]), "--interval", "1h", "--as-of", "01:00Z"));
        Assert.Throws<InvalidDataException>(() => Indicators.Read(Csv([Bar(0)]), "--interval", "1h", "--as-of", "2026-11-16T01:00:00.0000001Z"));
        var bytes = Csv(Enumerable.Range(0, 51).Select(i => Bar(i, 100 + i)).Reverse());
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, bytes);
            var data = await Command(0, "indicators", path, "--interval", "1h", "--as-of", "2026-11-18T06:01:00+03:00", "--require-latest");
            Assert.Equal(51, data["candle_count"]!.GetValue<int>());
            Assert.Equal("2026-11-16T00:00:00.000Z", data["first_open_utc"]!.ToString());
            Assert.Equal("2026-11-18T03:00:00.000Z", data["last_close_utc"]!.ToString());
            Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)), data["input_sha256"]!.ToString());
            Assert.Equal(125.5, data["ema50"]!.GetValue<double>());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void GapDuplicateUnclosedAndBadValuesAreRejected()
    {
        foreach (var i in new[] { 0, 2 })
        {
            Assert.Contains("Gap or duplicate", Assert.Throws<InvalidDataException>(() => Read([Bar(0), Bar(i)])).Message);
        }

        foreach (var time in new[] { "03:00", "02:30" })
        {
            Assert.Contains("cutoff", Assert.Throws<InvalidDataException>(() => Indicators.Read(Csv([Bar(0), Bar(1, 102), Bar(2, 104)]), "--interval", "1h", "--as-of", $"2026-11-16T{time}:00Z")).Message);
        }

        Assert.Throws<InvalidDataException>(() => Read([Bar(0).Replace(",99,100,", ",99,NaN,")]));
        Assert.Throws<InvalidDataException>(() => Read([Bar(0, volume: -1)]));
    }

    [Fact]
    public void RequireLatestAtAndJustAfterCutoffBoundary()
    {
        static JsonObject Load(int count, int us, bool strict = true) => Indicators.Read(
            Csv(Enumerable.Range(0, count).Select(i => Bar(i, 100 + i, minutes: 15))),
            ["--interval", "15m", "--as-of", Start.AddMinutes(30).AddMicroseconds(us).ToString("O"), .. (strict ? new[] { "--require-latest" } : Array.Empty<string>())]);
        Assert.Equal("2026-11-16T00:15:00.000Z", Load(1, 0)["last_close_utc"]!.ToString());
        Assert.Throws<InvalidDataException>(() => Load(2, 0));
        Assert.Contains("expected close 2026-11-16T00:30:00.000Z, last CSV close 2026-11-16T00:15:00.000Z", Assert.Throws<InvalidDataException>(() => Load(1, 1)).Message);
        Assert.Equal(100, Load(1, 1, false)["close"]!.GetValue<double>());
        Assert.Equal("2026-11-16T00:30:00.000Z", Load(2, 1)["last_close_utc"]!.ToString());
    }

    [Fact]
    public void WeeklyAlignmentAndTimezone()
    {
        const string cutoff = "2026-11-23T00:00:01Z";
        static JsonObject Load(int index, string time) => Indicators.Read(Csv([Bar(index)]), "--interval", "1w", "--as-of", time, "--require-latest");
        Assert.Equal("2026-11-23T00:00:00.000Z", Load(0, cutoff)["last_close_utc"]!.ToString());
        Assert.Throws<InvalidDataException>(() => Load(1, cutoff));
        Assert.Throws<ArgumentException>(() => Load(0, cutoff[..^1]));
    }
}
