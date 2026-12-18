using System.Globalization;
using System.Text.Json;
using Simulator.Application.Backtests;
using Simulator.Core.Replay;
using Simulator.Core.Veles;
using Xunit;

namespace Simulator.Core.Tests.Archive;

public sealed class FullCandlePartialVelesArchiveTests
{
    private static string? Archive => Environment.GetEnvironmentVariable("SIMULATOR_VELES_FULL_CANDLE_PARTIAL_ARCHIVE");
    public static bool HasArchive => !string.IsNullOrWhiteSpace(Archive);

    private static string? LinkArchive => Environment.GetEnvironmentVariable("SIMULATOR_VELES_LINK_SHORT_ARCHIVE");
    public static bool HasLinkArchive => !string.IsNullOrWhiteSpace(LinkArchive);

    [Fact(SkipUnless = nameof(HasArchive), Skip = "NEEDS_DATA: SIMULATOR_VELES_FULL_CANDLE_PARTIAL_ARCHIVE")]
    [Trait("Profile", "Archive")]
    public void Veles2013674506MatchesPartialExitsAndOpenPosition()
    {
        using var origin = JsonDocument.Parse(VelesEvidence.ReadVerified(Path.Combine(Archive!, "provenance.json"),
            "6ebc7d60c67e6db1bc78ebbd8d1259214590957cff291b0b4844903a58f2b1cf"));
        var source = Path.GetFullPath(origin.RootElement.GetProperty("source").GetString()!, Archive!);
        VelesEvidence.ReadVerified(source, origin.RootElement.GetProperty("source_sha256").GetString()!);
        using var evidence = JsonDocument.Parse(VelesEvidence.ReadVerified(
            Path.Combine(Path.GetDirectoryName(source)!, "veles-observations.json"),
            "b17fe86233f5210c95f5e00472274f7bf26c542c055aaff4ebafdcdea25d0933"));
        var observed = evidence.RootElement;
        var config = Path.Combine(Archive!, "config.dotnet.json");
        VelesEvidence.ReadVerified(config, "7647f3847bd2004e37e54d2429e56cf815a8fca4382be4a27b04c93f0fb5c440");
        var migrated = BacktestConfigLoader.Load(config);
        Assert.Equal("SOLUSDT", migrated.Symbol);
        Assert.Equal("LONG", migrated.Options.Side);
        Assert.Equal("partial", migrated.Options.Exit);
        Assert.Equal("Europe/Moscow", observed.GetProperty("timezone").GetString());
        Assert.Equal("https://veles.finance/cabinet/backtests/2013674506", observed.GetProperty("url").GetString());
        Assert.Equal("Full Candle", observed.GetProperty("mode").GetString());

        // При миграции архива по умолчанию применялся Candle. В наблюдаемом отчёте Veles использовался Full Candle.
        var request = migrated with { Options = migrated.Options with { Calculation = "Full Candle" } };
        var events = new List<GridEvent>();
        var report = new BacktestService().Run(request, events.Add).Report;
        var deals = observed.GetProperty("observations").EnumerateObject().ToArray();
        var orders = deals.SelectMany(deal => deal.Value.GetProperty("executions").EnumerateArray()).ToArray();
        var executions = events.Where(e => e.Kind is "fill" or "take" or "exit").ToArray();
        Assert.Equal(10, orders.Length);
        Assert.Equal(orders.Length, executions.Length);
        foreach (var (expected, actual) in orders.Zip(executions))
        {
            var kind = expected[0].GetString();
            var (eventKind, reason) = kind switch
            {
                "ENTRY" => ("fill", "market"),
                "TP1" or "TP2" => ("take", "TP"),
                "BREAK_EVEN" => ("exit", "BREAK_EVEN"),
                _ => throw new InvalidDataException($"Unexpected Veles order: {kind}"),
            };
            Assert.Equal(eventKind, actual.Kind);
            Assert.Equal(reason, actual.Leg?.Reason ?? actual.Decision);
            Assert.Equal(MoscowMinute(expected[1].GetString()!), actual.BarStartMs ?? actual.TimeMs);
            Assert.Equal(Number(expected[2]), actual.Price);
            Assert.Equal(Number(expected[3]), actual.Quantity!.Value, 9);
        }

        var closed = deals.Where(deal => deal.Value.GetProperty("veles_exit").ValueKind == JsonValueKind.String).ToArray();
        Assert.Equal(3, closed.Length);
        Assert.Equal(closed.Length, report.Replay.Trades.Count);
        foreach (var (expected, trade) in closed.Zip(report.Replay.Trades))
        {
            var finalOrder = expected.Value.GetProperty("executions")[2][0].GetString();
            Assert.Equal(MoscowMinute(expected.Name), trade.EntryMs);
            Assert.Equal(finalOrder == "TP2" ? "TP" : "BREAK_EVEN", trade.Reason);
            Assert.Equal(2, trade.ExitLegs.Count);
            // Строка TP2 в Veles отмечает минуту исполнения. Две строки безубытка отмечают её закрытие.
            var rowTime = MoscowMinute(expected.Value.GetProperty("veles_exit").GetString()!);
            Assert.Equal(rowTime + (finalOrder == "TP2" ? PreparedReplay.MinuteMs : 0), trade.ExitMs);
        }

        var openDeal = Assert.Single(deals, deal => deal.Value.GetProperty("veles_exit").ValueKind == JsonValueKind.Null);
        var open = Assert.IsType<OpenPosition>(report.Replay.Position);
        var pendingAdd = Assert.Single(openDeal.Value.GetProperty("pending_orders").EnumerateArray(),
            order => order[0].GetString() == "ADD");
        Assert.Equal(MoscowMinute(openDeal.Name), open.EntryMs);
        Assert.Equal(Number(openDeal.Value.GetProperty("executions")[0][3]), open.Quantity, 9);
        Assert.Equal(Number(pendingAdd[1]), open.NextOrderPrice);
        Assert.Equal(1, open.FilledOrders);
        Assert.Equal(1, open.ActiveOrders);
        Assert.Empty(open.ExitLegs);
    }

    [Fact(SkipUnless = nameof(HasLinkArchive), Skip = "NEEDS_DATA: SIMULATOR_VELES_LINK_SHORT_ARCHIVE")]
    [Trait("Profile", "Archive")]
    public void Veles2013947762MatchesShortEntryAndTwoPartialTakes()
    {
        using var inputs = JsonDocument.Parse(VelesEvidence.ReadVerified(Path.Combine(LinkArchive!, "inputs.json"),
            "2b60646c46754307a526b57708174bcb3ea5264d61d4ca80d1e28685185ce31d"));
        var sources = inputs.RootElement;
        var reference = sources.GetProperty("reference");
        using var evidence = JsonDocument.Parse(VelesEvidence.ReadVerified(Path.GetFullPath(reference.GetProperty("path").GetString()!, LinkArchive!),
            reference.GetProperty("sha256").GetString()!));
        var control = Assert.Single(evidence.RootElement.GetProperty("controls").EnumerateArray(),
            item => item.GetProperty("veles_url").GetString() == "https://veles.finance/cabinet/backtests/2013947762");
        var config = Path.Combine(LinkArchive!, "config.dotnet.json");
        VelesEvidence.ReadVerified(config, sources.GetProperty("config_sha256").GetString()!);
        var request = BacktestConfigLoader.Load(config);
        Assert.Equal("LINKUSDT-SHORT", control.GetProperty("pair").GetString());
        Assert.Equal("LINKUSDT", request.Symbol);
        Assert.Equal("SHORT", request.Options.Side);
        Assert.Equal("Full Candle", control.GetProperty("veles_mode").GetString());
        Assert.Equal("Full Candle", request.Options.Calculation);
        Assert.Equal("partial", request.Options.Exit);
        var date = control.GetProperty("date").GetString();
        var period = control.GetProperty("period");
        Assert.Equal(MoscowMinute($"{date} {period[0].GetString()}"), request.Start.ToUnixTimeMilliseconds());
        Assert.Equal(MoscowMinute($"{date} {period[1].GetString()}"), request.End.ToUnixTimeMilliseconds());

        var events = new List<GridEvent>();
        var report = new BacktestService().Run(request, events.Add).Report;
        var executions = events.Where(e => e.Kind is "fill" or "take" or "exit").ToArray();
        var orders = control.GetProperty("fills").EnumerateArray().ToArray();
        Assert.Equal(new[] { "fill", "take", "take" }, executions.Select(e => e.Kind));
        Assert.Equal(orders.Length, executions.Length);
        Assert.Equal("limit", executions[0].Decision);
        foreach (var (expected, actual) in orders.Zip(executions))
        {
            var minute = MoscowMinute(expected.GetProperty("execution_msk").GetString()!, "dd.MM.yyyy HH:mm");
            Assert.Equal(minute, actual.BarStartMs ?? actual.TimeMs);
            Assert.Equal(expected.GetProperty("price").GetDouble(), actual.Price);
            Assert.Equal(expected.GetProperty("quantity").GetDouble(), actual.Quantity!.Value, 9);
        }

        var replay = report.Replay;
        var closed = Assert.Single(replay.Trades);
        Assert.Null(replay.Position);
        Assert.Null(replay.Pending);
        Assert.Equal("SHORT", closed.Side);
        Assert.Equal("TP", closed.Reason);
        Assert.Equal(1, closed.FilledOrders);
        Assert.Equal(orders[0].GetProperty("quantity").GetDouble(), closed.Quantity, 9);
        Assert.Equal(orders[2].GetProperty("price").GetDouble(), closed.ExitPrice);
        Assert.Equal(executions.Skip(1).Select(e => e.Leg), closed.ExitLegs);
        Assert.All(closed.ExitLegs, leg => Assert.Equal("TP", leg.Reason));
        Assert.Equal(MoscowMinute(orders[2].GetProperty("execution_msk").GetString()!, "dd.MM.yyyy HH:mm")
            + PreparedReplay.MinuteMs, closed.ExitMs);
    }

    private static long MoscowMinute(string time, string format = "yyyy-MM-dd HH:mm") =>
        DateTimeOffset.ParseExact(time + " +03:00", format + " zzz", CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();

    private static double Number(JsonElement value) => double.Parse(value.GetString()!, CultureInfo.InvariantCulture);
}
