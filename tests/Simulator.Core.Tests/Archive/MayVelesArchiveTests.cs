using System.Globalization;
using System.Text.Json;
using Simulator.Application.Backtests;
using Simulator.Core.Replay;
using Simulator.Core.Veles;
using Xunit;

namespace Simulator.Core.Tests.Archive;

public sealed class MayVelesArchiveTests
{
    private static string? Archive => Environment.GetEnvironmentVariable("SIMULATOR_VELES_MAY_ARCHIVE");
    public static bool HasArchive => !string.IsNullOrWhiteSpace(Archive);

    [Theory(SkipUnless = nameof(HasArchive), Skip = "NEEDS_DATA: SIMULATOR_VELES_MAY_ARCHIVE")]
    [InlineData("2013681691", "192e0f62783a271dc2bcd8f7be68a73c62d8d30219496a8f6580d4d4c21cb3b6",
        "92474c65a0fe1137e21397d52a58362c73a49c1d8a8a9fc20e98177fc8664152", "4.165", "284.393")]
    [InlineData("2013681860", "846b5b2be6c6881f2db21f3a395f29e4cf20709bbdf9619c323c23c2382983c1",
        "bc9a37dcd7e4848b049f07c9197c2c8d7e2f21f68d914d05e834ac1e7bac812d", "1.350", "298.062")]
    [Trait("Profile", "Archive")]
    public void FullCandleMatchesVeles(string id, string evidenceSha, string configSha, string loss, string notional)
    {
        using var evidence = JsonDocument.Parse(VelesEvidence.ReadVerified(Path.Combine(Archive!, id + ".veles.json"), evidenceSha));
        var observed = evidence.RootElement;
        var configPath = Path.Combine(Archive!, id + ".config.json");
        VelesEvidence.ReadVerified(configPath, configSha);
        var request = BacktestConfigLoader.Load(configPath);
        Assert.Equal(id, observed.GetProperty("id").GetString());
        Assert.Equal("SOLUSDT", request.Symbol);
        Assert.Equal("LONG", request.Options.Side);
        Assert.Equal("Full Candle", request.Options.Calculation);
        Assert.Equal(observed.GetProperty("mode").GetString(), request.Options.Calculation);
        Assert.Equal(Time(observed, "start"), request.Start.ToUnixTimeMilliseconds());
        Assert.Equal(Time(observed, "end"), request.End.ToUnixTimeMilliseconds());

        var service = new BacktestService();
        var events = new List<GridEvent>();
        var report = service.Run(request, events.Add).Report;
        var orders = observed.GetProperty("orders").EnumerateArray().ToArray();
        var entries = orders.Where(order => order.GetProperty("kind").GetString() != "TP").ToArray();
        var fills = events.Where(e => e.Kind == "fill").ToArray();
        Assert.Equal(entries.Length, fills.Length);
        foreach (var (expected, actual) in entries.Zip(fills))
        {
            Assert.True(expected.GetProperty("filled").GetBoolean());
            Assert.Equal(expected.GetProperty("kind").GetString() == "entry" ? "market" : "add", actual.Decision);
            Assert.Equal(Time(expected, "time"), actual.BarStartMs ?? actual.TimeMs);
            Assert.Equal(expected.GetProperty("price").GetDouble(), actual.Price);
            Assert.Equal(expected.GetProperty("quantity").GetDouble(), actual.Quantity!.Value, 9);
        }

        var take = Assert.Single(orders, order => order.GetProperty("kind").GetString() == "TP");
        var replay = report.Replay;
        Assert.Equal(observed.GetProperty("closed").GetInt32(), replay.Trades.Count);
        Assert.Equal(observed.GetProperty("open").GetInt32(), replay.Position is null ? 0 : 1);
        if (take.GetProperty("filled").GetBoolean())
        {
            var trade = Assert.Single(replay.Trades);
            Assert.Null(replay.Position);
            Assert.Equal("TP", trade.Reason);
            Assert.Equal(take.GetProperty("price").GetDouble(), trade.ExitPrice);
            Assert.Equal(take.GetProperty("quantity").GetDouble(), trade.Quantity, 9);
            Assert.Equal(Time(take, "time") + PreparedReplay.MinuteMs, trade.ExitMs);
            Assert.Equal(observed.GetProperty("netUsdt").GetDouble(), report.Statistics.ClosedBalance.DisplayNetUsdt);
        }
        else
        {
            Assert.Empty(replay.Trades);
            var open = Assert.IsType<OpenPosition>(replay.Position);
            Assert.Equal(entries.Length, open.FilledOrders);
            Assert.Equal(take.GetProperty("quantity").GetDouble(), open.Quantity, 9);
            Assert.Empty(open.ExitLegs);
        }

        var comparisonReport = service.RunComparison(request, new HistoricalReplayManifest(configPath)).Result.Report;
        var basis = Assert.IsType<MinuteCloseMpuBasis>(comparisonReport.Statistics.MinuteCloseBasis);
        Assert.Equal(loss, basis.LossUsdt);
        Assert.Equal(notional, basis.PositionNotionalUsdt);
        var amount = observed.GetProperty("mpuUsdt").GetDecimal();
        var summary = new VelesSummary(observed.GetProperty("url").GetString()!, JsonSerializer.SerializeToElement(new
        {
            mpu_usdt = amount,
            closed_trades = observed.GetProperty("closed").GetInt32(),
            stop_exits = 0,
        }));
        var comparison = VelesComparison.Compare([VelesLocalRun.FromReport(id, comparisonReport)], summary, null,
            new(MpuRounding: VelesRounding.Truncate))!;
        var mpu = JsonSerializer.SerializeToElement(comparison.Fields["minute_close_mpu"]);
        Assert.Equal(Math.Abs(amount), mpu.GetProperty("LocalUsdt").GetDecimal());
        Assert.Equal(0m, mpu.GetProperty("DeltaUsdt").GetDecimal());
    }

    private static long Time(JsonElement item, string field) =>
        DateTimeOffset.Parse(item.GetProperty(field).GetString()!, CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();
}
