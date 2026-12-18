using System.Globalization;
using System.Text.Json;
using Simulator.Application.Backtests;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;
using Simulator.Core.Signals;
using Simulator.Core.Tests.History;
using Simulator.Core.Tests.References;
using Simulator.Core.Veles;
using Xunit;

namespace Simulator.Core.Tests.Archive;

public sealed class TickDataVelesArchiveTests(ITestOutputHelper output)
{
    private static string? Archive => Environment.GetEnvironmentVariable("SIMULATOR_VELES_TICK_DATA_ARCHIVE");
    public static bool HasArchive => !string.IsNullOrWhiteSpace(Archive);

    private static string? ClosedArchive => Environment.GetEnvironmentVariable("SIMULATOR_VELES_TICK_CLOSED_ARCHIVE");
    public static bool HasClosedArchive => HasArchive && !string.IsNullOrWhiteSpace(ClosedArchive);

    [Fact(SkipUnless = nameof(HasClosedArchive),
        Skip = "NEEDS_DATA: SIMULATOR_VELES_TICK_DATA_ARCHIVE and SIMULATOR_VELES_TICK_CLOSED_ARCHIVE")]
    [Trait("Profile", "Archive")]
    public void Veles2014252380ReplaysAddAndTwoTakesToClose()
    {
        var path = Path.Combine(ClosedArchive!, "veles-2014252380.json");
        using var evidence = JsonDocument.Parse(VelesEvidence.ReadVerified(path,
            "2324d85a751b846c6ce5dd78da155b49fcccf7dabe449ecbfef9921947ba4fd4"));
        using var filter = ReadEvidence("veles-2012654587-ac04-ac05-control.json",
            "9e6fa3dccfb795b8f10e9e74f9bcf4345b995ba851d0855002e34aa59fe8c32d");
        var observed = evidence.RootElement;
        Assert.Equal("2014252380", observed.GetProperty("id").GetString());
        Assert.Equal("Bybit Futures SOLUSDT", observed.GetProperty("market").GetString());
        Assert.Equal("LONG", observed.GetProperty("side").GetString());
        Assert.Equal("Tick Data", observed.GetProperty("mode").GetString());
        Assert.Equal("Полосы Боллинджера 5 минут", observed.GetProperty("filterUi").GetString());

        var window = observed.GetProperty("windowMsk");
        var start = Time(window, "startInclusive");
        var end = Time(window, "end");
        Assert.Equal(observed.GetProperty("bars").GetInt32() * PreparedReplay.MinuteMs, end - start);
        var grid = observed.GetProperty("grid");
        var takes = observed.GetProperty("takeProfit");
        var options = new ReplayOptions(Number(observed.GetProperty("budgetUsdt")), observed.GetProperty("leverage").GetInt32(),
            Number(observed.GetProperty("makerPercent")) / 100, Number(observed.GetProperty("takerPercent")) / 100, 0,
            Calculation: "Tick Data", Exit: "partial")
        {
            Grid = new(Percentages(grid, "offsetPercent"), Percentages(grid, "sharesPercent"), "CUSTOM", PullUp: .001),
            PartialExit = new(Percentages(takes, "offsetPercent").Zip(Percentages(takes, "sharesPercent"),
                (offset, share) => new TakeProfitLevel(offset, share)).ToArray()),
        };
        using var files = new TickDataBybitFixture();
        var request = new BacktestRequest(files.WriteManifest(Archive!), "SOLUSDT", DateTimeOffset.FromUnixTimeMilliseconds(start),
            DateTimeOffset.FromUnixTimeMilliseconds(end), options, BollingerStrategy(filter.RootElement));
        var report = new BacktestService().Run(request).Report;
        var orders = observed.GetProperty("orders").EnumerateArray().ToArray();
        Assert.Equal(new[] { "entry", "add", "TP1", "TP2" }, orders.Select(order => order.GetProperty("kind").GetString()));
        Assert.All(orders, order => Assert.Equal("Исполнен", order.GetProperty("status").GetString()));
        Assert.Equal(Time(orders[0], "filledMsk"), Assert.Single(report.EntrySignals));

        var trace = Assert.IsAssignableFrom<IReadOnlyList<GridEvent>>(report.TickTrace);
        var executions = trace.Where(e => e.Kind is "fill" or "take" or "exit").ToArray();
        Assert.Equal(new[] { "fill", "fill", "take", "take" }, executions.Select(e => e.Kind));
        Assert.Equal("market", executions[0].Decision);
        Assert.Equal("add", executions[1].Decision);
        foreach (var (expected, actual) in orders.Zip(executions))
        {
            AssertObserved(actual, expected, "filledMsk", "quantitySol", "priceUsdt");
        }

        var activations = trace.Where(e => e.Kind == "take_activated").ToArray();
        Assert.Equal(new int?[] { 0, 0, 1 }, activations.Select(e => e.Order));
        Assert.Equal(executions[0].TradeTickTimeSeconds, activations[0].TradeTickTimeSeconds);
        AssertObserved(activations[1], orders[2], "createdMsk", "quantitySol", "priceUsdt");
        AssertObserved(activations[2], orders[3], "createdMsk", "quantitySol", "priceUsdt");
        Assert.Equal(executions[1].TradeTickTimeSeconds, activations[1].TradeTickTimeSeconds);
        Assert.Equal(executions[2].TradeTickTimeSeconds, activations[2].TradeTickTimeSeconds);

        var deal = observed.GetProperty("deal");
        Assert.Equal("Профит", deal.GetProperty("outcome").GetString());
        Assert.Equal("2/2", deal.GetProperty("grid").GetString());
        var closed = Assert.Single(report.Replay.Trades);
        Assert.Null(report.Replay.Position);
        Assert.Null(report.Replay.Pending);
        Assert.Equal("LONG", closed.Side);
        Assert.Equal("TP", closed.Reason);
        Assert.Equal(2, closed.FilledOrders);
        Assert.Equal(deal.GetProperty("takeCount").GetInt32(), closed.ExitLegs.Count);
        Assert.All(closed.ExitLegs, leg => Assert.Equal("TP", leg.Reason));
        Assert.Equal(orders.Take(2).Sum(order => Number(order.GetProperty("quantitySol"))), closed.Quantity, 9);
        Assert.Equal(closed.Quantity, closed.ExitLegs.Sum(leg => leg.Quantity), 9);
        Assert.Equal(executions[^1].TimeMs, closed.ExitMs);
        Assert.Equal(Time(deal, "closeMsk"), executions[^1].BarStartMs);
        Assert.Equal(Number(deal.GetProperty("netUsdt")), report.Statistics.ClosedBalance.DisplayNetUsdt);
        ReferenceCoverage.Record(new($"{typeof(TickDataVelesArchiveTests).FullName}.{nameof(Veles2014252380ReplaysAddAndTwoTakesToClose)}", null),
            request.Symbol, request.Options.Calculation, DateTimeOffset.FromUnixTimeMilliseconds(start), DateTimeOffset.FromUnixTimeMilliseconds(end),
            [observed.GetProperty("id").GetString()!], path, Path.Combine(Archive!, "veles-2012654587-ac04-ac05-control.json"),
            Path.Combine(Archive!, "bybit-raw", "SOLUSDT2026-11-25.csv.gz"), Path.Combine(Archive!, "market", "trade-warm104.json"));
    }

    [Fact(SkipUnless = nameof(HasArchive), Skip = "NEEDS_DATA: SIMULATOR_VELES_TICK_DATA_ARCHIVE")]
    [Trait("Profile", "Archive")]
    public void Veles2012654587ReplaysPartialTakeFromBybitTicks()
    {
        using var files = new TickDataBybitFixture();
        using var evidence = ReadEvidence("2012654587.veles.json",
            "12cc54b65eeffc8586c0aad32b1eb1ae6e7df84496248f5a28f9eeea15c5b507");
        using var filterEvidence = ReadEvidence("veles-2012654587-ac04-ac05-control.json",
            "9e6fa3dccfb795b8f10e9e74f9bcf4345b995ba851d0855002e34aa59fe8c32d");
        using var pair = ReadEvidence("veles-2014222720-mpu-control-result.json",
            "50f27088dacd07f639039260c335fcbef73bd99067e3b1b4a934acf033c42291");
        var expected = evidence.RootElement;
        var orders = expected.GetProperty("orders").EnumerateArray().ToDictionary(o => o.GetProperty("kind").GetString()!);
        var manifestPath = files.WriteManifest(Archive!);
        var manifest = new HistoricalReplayManifest(manifestPath);
        var history = manifest.Load(includeCandleOpen: true);
        var options = new ReplayOptions(100, 1, .0002, .00055, 0, Calculation: "Tick Data", Exit: "partial")
        {
            Grid = new([0, .40], [.50, .50], "CUSTOM"),
            PartialExit = new([new(.005, .50), new(.01, .50)]),
        };
        var knownEntry = Time(orders["entry"], "time");
        var dataset = new ReplayDataset(history.Data, files.Start, files.End, files.WarmStart, "SOLUSDT", history.TradeTicks,
            includeCandleOpen: true);
        var trace = new List<GridEvent>();
        var controlled = ReplayEngine.RunReport(dataset.Prepare(files.Start, files.End, [knownEntry], options, new([], [], [])),
            null, null, trace.Add);
        Verify(controlled, trace);

        var strategy = BollingerStrategy(filterEvidence.RootElement);
        var scheduledEvents = new List<GridEvent>();
        var request = new BacktestRequest(manifestPath, "SOLUSDT", DateTimeOffset.FromUnixTimeMilliseconds(files.Start),
            DateTimeOffset.FromUnixTimeMilliseconds(files.End), options, strategy);
        var service = new BacktestService();
        var result = service.Run(request, scheduledEvents.Add);
        Assert.Equal(knownEntry, result.Report.EntrySignals[0]);
        Verify(result.Report, scheduledEvents);
        var tickTrace = Assert.IsAssignableFrom<IReadOnlyList<GridEvent>>(result.Report.TickTrace);
        Assert.Equal(scheduledEvents.Where(e => e.TradeTickTimeSeconds is not null), tickTrace);
        var config = JsonSerializer.SerializeToElement(new { calculation = "Tick Data" });
        var artifacts = ReplayArtifactWriter.Encode(new(config, "", manifest.Sources, result.InputSha256, []),
            [new("configured", SignalScheduleMode.UnionCloses, result.Report, config,
                new Dictionary<ReplaySignalStage, SignalStageCoverage>(), history.Window.Coverage)]);
        using var savedTrace = JsonDocument.Parse(artifacts["configured-tick-events.json"]);
        Assert.Collection(savedTrace.RootElement.EnumerateArray(),
            row => AssertSaved(row, "fill", 1795501500.1335m),
            row => AssertSaved(row, "take_activated", 1795501500.1335m),
            row => AssertSaved(row, "take", 1795502093.0514m),
            row => AssertSaved(row, "take_activated", 1795502093.0514m));
        var first = pair.RootElement.GetProperty("original");
        var control = pair.RootElement.GetProperty("control");
        VerifyMpu(result.Report, first.GetProperty("mpuUsdt").GetDecimal(), first.GetProperty("mpuPercent").GetDecimal(), 1.563);
        VerifyMpu(controlled, first.GetProperty("mpuUsdt").GetDecimal(), first.GetProperty("mpuPercent").GetDecimal(), 1.563);
        using var savedReport = JsonDocument.Parse(artifacts["results.json"]);
        var savedMpu = savedReport.RootElement.GetProperty("results")[0].GetProperty("veles_tick_open_mpu");
        Assert.Equal(-3.33m, savedMpu.GetProperty("display_usdt").GetDecimal());
        Assert.Equal(-7.78m, savedMpu.GetProperty("display_percent").GetDecimal());

        var shares = control.GetProperty("tpSharePercent");
        var other = service.Run(request with
        {
            Options = options with
            {
                PartialExit = new([new(.005, shares[0].GetDouble() / 100), new(.01, shares[1].GetDouble() / 100)]),
            },
        }).Report;
        Assert.Equal(knownEntry, other.EntrySignals[0]);
        var open = Assert.IsType<OpenPosition>(other.Replay.Position);
        Assert.Empty(other.Replay.Trades);
        Assert.Equal(control.GetProperty("remainingSol").GetDouble(), open.Quantity, 9);
        Assert.Equal(1, open.FilledOrders);
        Assert.Equal(1, open.ActiveOrders);
        Assert.Single(open.ExitLegs);
        var otherTrace = Assert.IsAssignableFrom<IReadOnlyList<GridEvent>>(other.TickTrace);
        var entryB = Assert.Single(otherTrace, e => e.Kind == "fill");
        var takeB = Assert.Single(otherTrace, e => e.Kind == "take");
        var activateB = otherTrace.Where(e => e.Kind == "take_activated").ToArray();
        Assert.Equal(2, activateB.Length);
        AssertObserved(entryB, control.GetProperty("entry"), "timeMsk", "quantitySol");
        AssertObserved(takeB, control.GetProperty("tp1"), "filledMsk", "quantitySol");
        AssertObserved(activateB[0], control.GetProperty("tp1"), "createdMsk", "quantitySol");
        AssertObserved(activateB[1], control.GetProperty("pendingTp2"), "createdMsk", "quantitySol");
        Assert.Equal(control.GetProperty("pendingAdd").GetProperty("price").GetDouble(), open.NextOrderPrice);
        Assert.Equal(control.GetProperty("entry").GetProperty("feeDisplayedUsdt").GetDouble(), Math.Round(entryB.Fee!.Value, 2));
        VerifyMpu(other, control.GetProperty("mpuHeadlineUsdt").GetDecimal(), control.GetProperty("mpuHeadlinePercent").GetDecimal(), 2.745);
        VerifyMpu(other, control.GetProperty("mpuDealRowUsdt").GetDecimal(), control.GetProperty("mpuDealRowPercent").GetDecimal(), 2.745);
        output.WriteLine("Both Veles reports: same −3.33 USDT / −7.78%, with distinct C# remaining-position losses.");

        void Verify(ReplayReport replay, List<GridEvent> actual)
        {
            var entry = Assert.Single(actual, e => e.Kind == "fill");
            var take = Assert.Single(actual, e => e.Kind == "take");
            var activations = actual.Where(e => e.Kind == "take_activated").ToArray();
            Assert.Equal(2, activations.Length);
            AssertObserved(entry, orders["entry"], "time");
            AssertObserved(take, orders["TP1"], "time");
            AssertObserved(activations[0], orders["TP1"], "created");
            AssertObserved(activations[1], orders["TP2"], "created");
            Assert.True(entry.TradeTickTimeSeconds < take.TradeTickTimeSeconds);
            Assert.Equal(1795502093.0514m, take.TradeTickTimeSeconds);
            Assert.Empty(replay.Replay.Trades);
            var position = Assert.IsType<OpenPosition>(replay.Replay.Position);
            Assert.Equal(.3, position.Quantity, 9);
            Assert.Equal(orders["add"].GetProperty("price").GetDouble(), position.NextOrderPrice);
            Assert.Equal(1, position.ActiveOrders);
            Assert.Equal(1, position.FilledOrders);
            Assert.Single(position.ExitLegs);
            Assert.Equal(orders["entry"].GetProperty("feeUsdt").GetDouble(), Math.Round(entry.Fee!.Value, 2));
        }
    }

    private static SignalStrategy BollingerStrategy(JsonElement evidence)
    {
        var filter = evidence.GetProperty("source").GetProperty("configuration");
        var left = filter.GetProperty("left");
        var right = filter.GetProperty("right");
        Assert.Equal("Candle", left.GetProperty("name").GetString());
        Assert.Equal("CLOSE", left.GetProperty("source").GetString());
        Assert.Equal("По закрытию", left.GetProperty("evaluation").GetString());
        Assert.Equal("По закрытию", right.GetProperty("evaluation").GetString());
        Assert.Equal("Меньше", filter.GetProperty("operator").GetString());
        var candle = new SignalOperand(new(ClosedValueKind.Candle, left.GetProperty("periodMinutes").GetInt32()),
            left.GetProperty("shift").GetInt32());
        var lower = new SignalOperand(ClosedIndicatorSpec.ForResearch(right.GetProperty("name").GetString()!,
            right.GetProperty("periodMinutes").GetInt32(), new Dictionary<string, object?>
            {
                ["period"] = right.GetProperty("period").GetInt32(),
                ["k"] = right.GetProperty("k").GetInt32(),
            }), right.GetProperty("shift").GetInt32());
        return new(SignalScheduleMode.UnionCloses, new([[new(candle, SignalOperator.LessThan, lower)]]));
    }

    private static double[] Percentages(JsonElement source, string field) =>
        source.GetProperty(field).EnumerateArray().Select(value => Number(value) / 100).ToArray();

    private static double Number(JsonElement value) => value.ValueKind == JsonValueKind.String
        ? double.Parse(value.GetString()!, CultureInfo.InvariantCulture) : value.GetDouble();

    private static JsonDocument ReadEvidence(string file, string hash)
    {
        var path = Path.Combine(Archive!, file);
        using var stream = File.OpenRead(path);
        TickDataBybitFixture.VerifyHash(stream, hash, path);
        return JsonDocument.Parse(stream);
    }

    private static void VerifyMpu(ReplayReport report, decimal expectedUsdt, decimal expectedPercent, double remainingMpu)
    {
        var mpu = Assert.IsType<VelesTickOpenMpu>(report.Statistics.VelesOpenMpu);
        Assert.Equal(0.6m, mpu.InitialFillQuantity);
        Assert.Equal(71.46m, mpu.InitialFillPrice);
        Assert.Equal(65.90m, mpu.MinimumTradeClose);
        Assert.Equal(TickDataBybitFixture.At("2026-11-25T14:44:00Z"), mpu.MinimumTradeCloseMinuteMs);
        Assert.Equal(3.336m, mpu.LossUsdt);
        Assert.Equal(expectedUsdt, mpu.DisplayUsdt);
        Assert.Equal(expectedPercent, mpu.DisplayPercent);
        Assert.Equal(remainingMpu, report.Statistics.MinuteCloseMpu, 9);
    }

    private static void AssertSaved(JsonElement value, string kind, decimal time)
    {
        Assert.Equal(kind, value.GetProperty("kind").GetString());
        Assert.Equal(time, value.GetProperty("trade_tick_time_seconds").GetDecimal());
    }

    private static long Time(JsonElement order, string field) => TickDataBybitFixture.At(order.GetProperty(field).GetString()!);

    private static void AssertObserved(GridEvent actual, JsonElement expected, string timeField, string quantityField = "quantity",
        string priceField = "price")
    {
        Assert.Equal(Time(expected, timeField), actual.BarStartMs);
        Assert.Equal(Number(expected.GetProperty(priceField)), actual.Price);
        Assert.Equal(Number(expected.GetProperty(quantityField)), actual.Quantity!.Value, 9);
    }
}
