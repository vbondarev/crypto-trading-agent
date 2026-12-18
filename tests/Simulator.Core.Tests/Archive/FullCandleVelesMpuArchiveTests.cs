using System.Globalization;
using System.Text.Json;
using Simulator.Application.Backtests;
using Simulator.Core.Replay;
using Simulator.Core.Veles;
using Xunit;

namespace Simulator.Core.Tests.Archive;

public sealed class FullCandleVelesMpuArchiveTests
{
    private static string? Archive => Environment.GetEnvironmentVariable("SIMULATOR_VELES_OPENING_TAKE_ARCHIVE");
    public static bool HasArchive => !string.IsNullOrWhiteSpace(Archive);

    [Fact(SkipUnless = nameof(HasArchive), Skip = "NEEDS_DATA: SIMULATOR_VELES_OPENING_TAKE_ARCHIVE")]
    [Trait("Profile", "Archive")]
    public void Veles2013686512MatchesMpuAfterTwoFillsAndTakeAtOpen()
    {
        using var origin = JsonDocument.Parse(VelesEvidence.ReadVerified(Path.Combine(Archive!, "provenance.json"),
            "bcb2e86c94e00485180fc578759d598b11b4aa4be2bb4ed0b5236204834e2d4a"));
        var provenance = origin.RootElement;
        VelesEvidence.ReadVerified(Path.GetFullPath(provenance.GetProperty("source").GetString()!, Archive!),
            provenance.GetProperty("source_sha256").GetString()!);
        var reference = provenance.GetProperty("removed_fields").GetProperty("reference");
        var referencePath = Path.GetFullPath(reference.GetProperty("path").GetString()!, Archive!);
        var summary = VelesEvidence.ReadSummary(VelesEvidence.ReadVerified(referencePath, reference.GetProperty("sha256").GetString()!));
        var sourceRoot = Path.GetDirectoryName(Path.GetDirectoryName(referencePath))!;
        using var evidence = JsonDocument.Parse(VelesEvidence.ReadVerified(
            Path.Combine(sourceRoot, "veles-mpu-audit-15d71c5", "october-volume-control-2013686512.json"),
            "29f26b3539d2de8b9cc8ffc8b822da5060f8964b1eb0405be424a7f02191328b"));
        var observed = evidence.RootElement;
        Assert.Equal("https://veles.finance/cabinet/backtests/2013686512", summary.Url);
        Assert.Equal(summary.Url, observed.GetProperty("veles_backtest_url").GetString());

        var config = Path.Combine(Archive!, "config.dotnet.json");
        VelesEvidence.ReadVerified(config, "2575d7cb64fdcad4812f77e13b677bb717f237916ca9597b214cf2c15d6bafae");
        var request = BacktestConfigLoader.Load(config);
        Assert.Equal("SOLUSDT", request.Symbol);
        Assert.Equal("LONG", request.Options.Side);
        Assert.Equal("Full Candle", request.Options.Calculation);
        Assert.Equal(observed.GetProperty("calculation").GetString(), request.Options.Calculation);
        Assert.Equal("fixed", request.Options.Exit);
        var period = observed.GetProperty("period_msk");
        Assert.Equal(Time(period[0]), request.Start.ToUnixTimeMilliseconds());
        Assert.Equal(Time(period[1]), request.End.ToUnixTimeMilliseconds());

        var service = new BacktestService();
        var events = new List<GridEvent>();
        var replay = service.Run(request, events.Add).Report.Replay;
        var fills = events.Where(e => e.Kind == "fill").ToArray();
        var expectedFills = observed.GetProperty("fills").EnumerateArray().ToArray();
        Assert.Equal(new[] { "market", "add" }, fills.Select(e => e.Decision));
        Assert.Equal(expectedFills.Length, fills.Length);
        foreach (var (expected, actual) in expectedFills.Zip(fills))
        {
            Assert.Equal(Time(expected.GetProperty("executed_msk")), actual.BarStartMs);
            Assert.Equal(Number(expected.GetProperty("price")), actual.Price);
            Assert.Equal(Number(expected.GetProperty("quantity")), actual.Quantity!.Value, 9);
        }

        var expectedExit = observed.GetProperty("exit");
        var openingMinute = Time(expectedExit.GetProperty("order_executed_msk"));
        var take = Assert.Single(events, e => e.Kind == "take");
        Assert.Equal("open", take.Decision);
        Assert.Equal(openingMinute, take.BarStartMs);
        Assert.Equal(Time(observed.GetProperty("bybit_trade_candle_open_msk")), take.BarStartMs);
        Assert.Equal(Number(expectedExit.GetProperty("price")), take.Price);
        Assert.Equal(Number(expectedExit.GetProperty("quantity")), take.Quantity!.Value, 9);
        var trade = Assert.Single(replay.Trades);
        Assert.Null(replay.Position);
        Assert.Equal(2, trade.FilledOrders);
        Assert.Equal(Number(observed.GetProperty("average_entry_usdt")), trade.EntryPrice, 9);
        Assert.Equal(Number(observed.GetProperty("quantity_sol")), trade.Quantity, 9);
        Assert.Equal(expectedExit.GetProperty("reason").GetString(), trade.Reason);
        Assert.Equal(openingMinute + PreparedReplay.MinuteMs, trade.ExitMs);

        var report = service.RunComparison(request, new HistoricalReplayManifest(config)).Result.Report;
        var basis = Assert.IsType<MinuteCloseMpuBasis>(report.Statistics.MinuteCloseBasis);
        Assert.Equal("2.080", basis.LossUsdt);
        Assert.Equal("187.980", basis.PositionNotionalUsdt);
        var comparison = VelesComparison.Compare([VelesLocalRun.FromReport("2013686512", report)], summary, null,
            new(MpuRounding: VelesRounding.Truncate))!;
        var mpu = JsonSerializer.SerializeToElement(comparison.Fields["minute_close_mpu"]);
        var displayed = summary.PlatformResults.GetProperty("mpu_usdt").GetDecimal();
        Assert.Equal(Number(observed.GetProperty("observed_veles_mpu_usdt")), (double)displayed);
        Assert.Equal(displayed, mpu.GetProperty("LocalUsdt").GetDecimal());
        Assert.Equal(0m, mpu.GetProperty("DeltaUsdt").GetDecimal());
    }

    private static long Time(JsonElement value) =>
        DateTimeOffset.Parse(value.GetString()!, CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();

    private static double Number(JsonElement value) => double.Parse(value.GetString()!, CultureInfo.InvariantCulture);
}
