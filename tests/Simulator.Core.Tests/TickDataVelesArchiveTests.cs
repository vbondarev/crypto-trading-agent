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
        var path = Path.Combine(Archive!, "2012654587.veles.json");
        using var stream = File.OpenRead(path);
        TickDataBybitFixture.VerifyHash(stream, "12cc54b65eeffc8586c0aad32b1eb1ae6e7df84496248f5a28f9eeea15c5b507", path);
        using var evidence = JsonDocument.Parse(stream);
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

        var candle = new SignalOperand(new(ClosedValueKind.Candle, 5));
        var lower = new SignalOperand(ClosedIndicatorSpec.ForResearch("Bollinger Bands (Lower)", 5,
            new Dictionary<string, object?> { ["period"] = 20, ["k"] = 2 }));
        var strategy = new SignalStrategy(SignalScheduleMode.UnionCloses, new([[new(candle, SignalOperator.LessThan, lower)]]));
        var scheduledEvents = new List<GridEvent>();
        var result = new BacktestService().Run(new(manifestPath, "SOLUSDT", DateTimeOffset.FromUnixTimeMilliseconds(files.Start),
            DateTimeOffset.FromUnixTimeMilliseconds(files.End), options, strategy), scheduledEvents.Add);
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
        output.WriteLine($"Model check with Bollinger 20/2; open MPU in Veles {expected.GetProperty("mpuUsdt").GetDouble():F2}; " +
            $"minute-close MPU for the local report {result.Report.Statistics.MinuteCloseMpu:F3}.");
        output.WriteLine($"Local cash commissions: market {scheduledEvents.First(e => e.Kind == "fill").Fee:F6}; " +
            $"TP1 {scheduledEvents.First(e => e.Kind == "take").Fee:F6}; total {result.Report.Replay.Fees:F6}.");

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

    private static void AssertSaved(JsonElement value, string kind, decimal time)
    {
        Assert.Equal(kind, value.GetProperty("kind").GetString());
        Assert.Equal(time, value.GetProperty("trade_tick_time_seconds").GetDecimal());
    }

    private static long Time(JsonElement order, string field) => TickDataBybitFixture.At(order.GetProperty(field).GetString()!);

    private static void AssertObserved(GridEvent actual, JsonElement expected, string timeField)
    {
        Assert.Equal(Time(expected, timeField), actual.BarStartMs);
        Assert.Equal(expected.GetProperty("price").GetDouble(), actual.Price);
        Assert.Equal(expected.GetProperty("quantity").GetDouble(), actual.Quantity!.Value, 9);
    }
}
