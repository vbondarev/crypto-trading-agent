using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Analytics.Commands;
using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;
using Simulator.Core.Tests.Application;
using Xunit;

namespace Simulator.Core.Tests.Indicators;

using Indicators = Analytics.Commands.Indicators;

public sealed class SharedIndicatorTests
{
    private static readonly DateTimeOffset Monday = new(2024, 12, 23, 0, 0, 0, TimeSpan.Zero);

    private static byte[] Csv(IEnumerable<HistoryBar> bars)
    {
        var lines = bars.Select(b => FormattableString.Invariant(
            $"{b.Prices.StartMs},{b.Prices.Open:R},{b.Prices.High:R},{b.Prices.Low:R},{b.Prices.Close:R},{b.Volume:R}"));
        return Encoding.UTF8.GetBytes("start_ms,open,high,low,close,volume_base\n" + string.Join('\n', lines));
    }

    [Theory]
    [InlineData("15m", 15)]
    [InlineData("1h", 60)]
    [InlineData("4h", 240)]
    [InlineData("1d", 1440)]
    [InlineData("1w", 10080)]
    public async Task ReversedCsvMatchesReplayBeforeAndAfterJson(string interval, int minutes)
    {
        var history = Enumerable.Range(0, 50).Select(i =>
        {
            var price = 100 + Math.Sin(i) * 2;
            return new HistoryBar(new Candle(Monday.AddMinutes(i * minutes).ToUnixTimeMilliseconds(),
                price, price + 1, price - 1, price), i + 1);
        }).ToArray();
        var last = Monday.AddMinutes(50 * minutes);
        var end = last.AddMinutes(minutes);
        var rows = Enumerable.Range(0, minutes).Select(i => new HistoryBar(
            new Candle(last.AddMinutes(i).ToUnixTimeMilliseconds(), 103, 105, 102, 104), 2));
        var replay = new ClosedSeries(rows, new Dictionary<int, HistoryBar[]> { [minutes] = history });
        var bytes = Csv(history.Append(new HistoryBar(new Candle(last.ToUnixTimeMilliseconds(),
            103, 105, 102, 104), minutes * 2)).Reverse());
        string[] args = ["--interval", interval, "--as-of",
            end.AddMilliseconds(1).ToOffset(TimeSpan.FromHours(3)).ToString("O", CultureInfo.InvariantCulture), "--require-latest"];
        var result = Indicators.Read(bytes, args);
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);
            var json = await AnalyticsTests.Command(0, ["indicators", path, .. args]);
            Assert.Equal(51, json["candle_count"]!.GetValue<int>());
            Assert.Equal(interval, json["interval"]!.GetValue<string>());
            Assert.Equal(104d, json["close"]!.GetValue<double>());
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), json["input_sha256"]!.GetValue<string>());
            Assert.Equal(Monday, DateTimeOffset.Parse(json["first_open_utc"]!.ToString(), CultureInfo.InvariantCulture));
            Assert.Equal(end, DateTimeOffset.Parse(json["last_close_utc"]!.ToString(), CultureInfo.InvariantCulture));
            Assert.Equal(end.AddMilliseconds(1), DateTimeOffset.Parse(json["as_of_utc"]!.ToString(), CultureInfo.InvariantCulture));

            void Check(string key, ClosedIndicatorSpec spec)
            {
                var value = replay.ValueAt(spec, end.ToUnixTimeMilliseconds());
                Assert.NotNull(value);
                var bits = BitConverter.DoubleToInt64Bits(value.Value);
                Assert.Equal(bits, BitConverter.DoubleToInt64Bits(result[key]!.GetValue<double>()));
                Assert.Equal(bits, BitConverter.DoubleToInt64Bits(json[key]!.GetValue<double>()));
            }

            Check("ema20", new(ClosedValueKind.ExponentialMovingAverage, minutes) { Period = 20 });
            Check("ema50", new(ClosedValueKind.ExponentialMovingAverage, minutes) { Period = 50 });
            Check("rsi14", new(ClosedValueKind.RelativeStrengthIndex, minutes) { Period = 14 });
            Check("atr14", ClosedIndicatorSpec.ForResearch("Average True Range", minutes));
            Check("atr14_pct", ClosedIndicatorSpec.ForResearch("Average True Range (%)", minutes));
            Check("rvol20", ClosedIndicatorSpec.ForResearch("Relative Volume (Previous Median)", minutes));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void WeeklyCutoffIsExclusiveAndRequiresMonday()
    {
        static void Read(DateTimeOffset open, DateTimeOffset cutoff) =>
            Indicators.Read(Csv([new HistoryBar(new Candle(open.ToUnixTimeMilliseconds(), 100, 100, 100, 100))]),
                "--interval", "1w", "--as-of", cutoff.ToString("O", CultureInfo.InvariantCulture), "--require-latest");

        var end = Monday.AddDays(7);
        Assert.Throws<InvalidDataException>(() => Read(Monday, end.AddMilliseconds(-1)));
        Assert.Throws<InvalidDataException>(() => Read(Monday, end));
        Read(Monday, end.AddMilliseconds(1));
        Assert.Throws<InvalidDataException>(() => Read(Monday.AddDays(3), end.AddDays(4)));
        Assert.Throws<InvalidDataException>(() => Read(Monday, end.AddDays(7).AddMilliseconds(1)));
    }

    [Fact]
    public void RelativeVolumeUsesOnlyThePreviousTwentyBars()
    {
        var bars = Enumerable.Range(1, 22).Select(i =>
            new HistoryBar(new Candle(Monday.AddHours(i).ToUnixTimeMilliseconds(), 100, 100, 100, 100),
                i == 22 ? 46 : i)).ToArray();
        Assert.Null(IndicatorSnapshot.Calculate(bars[..20], 60).RelativeVolume20);
        Assert.Equal(2d, IndicatorSnapshot.Calculate(bars[..21], 60).RelativeVolume20);
        Assert.Equal(4d, IndicatorSnapshot.Calculate(bars, 60).RelativeVolume20);
    }

    [Fact]
    public void RisingRsiPreservesCoreComparisonAtOneHundred()
    {
        var bars = Enumerable.Range(0, 19).Select(i =>
        {
            var price = 100 + i * 0.1;
            return new HistoryBar(new Candle(Monday.AddHours(i).ToUnixTimeMilliseconds(), price, price, price, price));
        }).ToArray();
        var result = Indicators.Read(Csv(bars), "--interval", "1h", "--as-of", "2024-12-24T00:00:00Z");
        var rsi = result["rsi14"]!.GetValue<double>();
        Assert.Equal(Math.BitIncrement(100d), rsi);
        Assert.True(rsi > 100);
    }
}
