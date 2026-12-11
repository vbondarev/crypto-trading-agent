using System.Text.Json;
using Simulator.WebApi;
using Xunit;

namespace Simulator.Core.Tests;

public sealed class TickDataVelesArchiveTests(ITestOutputHelper output)
{
    private static string? Archive => Environment.GetEnvironmentVariable("SIMULATOR_VELES_TICK_DATA_ARCHIVE");
    public static bool HasArchive => !string.IsNullOrWhiteSpace(Archive);

    [Fact(SkipUnless = nameof(HasArchive), Skip = "NEEDS_DATA: SIMULATOR_VELES_TICK_DATA_ARCHIVE")]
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

        var filter = filterEvidence.RootElement.GetProperty("source").GetProperty("configuration");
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
        var strategy = new SignalStrategy(SignalScheduleMode.UnionCloses, new([[new(candle, SignalOperator.LessThan, lower)]]));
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

    private static void AssertObserved(GridEvent actual, JsonElement expected, string timeField, string quantityField = "quantity")
    {
        Assert.Equal(Time(expected, timeField), actual.BarStartMs);
        Assert.Equal(expected.GetProperty("price").GetDouble(), actual.Price);
        Assert.Equal(expected.GetProperty(quantityField).GetDouble(), actual.Quantity!.Value, 9);
    }
}
