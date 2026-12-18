using Simulator.Application.Storage;
using Simulator.Core.Replay;
using Simulator.Core.Tests.Benchmarks;
using Simulator.Core.Tests.Fixtures;
using Xunit;

namespace Simulator.Core.Tests.Replay;

public sealed class S01ReplayTests
{
    private const long Midnight = 1_767_225_600_000; // 1 января 2026 года, 00:00 UTC.
    private const long Minute = PreparedReplay.MinuteMs;
    private static readonly InstrumentRules Instrument = new(0.01m, 0.01, 0.01, 5);
    private static readonly ReplayOptions Options = new(100, 1, 0.0005, 0.001, 0.02);

    [Fact]
    public void SyntheticTradeMatchesManualCalculation()
    {
        var result = ReplayEngine.Run(Synthetic(Midnight + Minute));
        var trade = Assert.IsType<ClosedTrade>(result.Trade);

        Assert.Equal(Midnight + Minute, trade.EntryMs);
        Assert.Equal(Midnight + 3 * Minute, trade.ExitMs);
        Assert.Equal("LONG", trade.Side);
        Assert.Equal("TP", trade.Reason);
        Assert.Equal(1, trade.FilledOrders);
        Assert.Equal(100, trade.EntryPrice);
        Assert.Equal(102, trade.ExitPrice);
        Assert.Equal(1, trade.Quantity);
        Assert.Equal(2, trade.PricePnl);
        Assert.Equal(0.1, trade.EntryFee, S01Fixture.MoneyTolerance);
        Assert.Equal(0.051, trade.ExitFee, S01Fixture.MoneyTolerance);
        Assert.Equal(1.849, trade.Net, S01Fixture.MoneyTolerance);
        Assert.Equal(1.849, result.TotalNet, S01Fixture.MoneyTolerance);
        Assert.Null(result.Position);
    }

    [Fact]
    public void EntryAtEndOfWindowDoesNotTrade()
    {
        var result = ReplayEngine.Run(Synthetic(Midnight + 3 * Minute));

        Assert.True(result.EntryDeferred);
        Assert.Null(result.Position);
        Assert.Null(result.Trade);
        Assert.Equal(0, result.Fees);
    }

    [Fact]
    public void EntryBelowExchangeMinimumDoesNotTrade()
    {
        var result = ReplayEngine.Run(Synthetic(Midnight + Minute, Options with { Budget = 4 }));

        Assert.True(result.EntryRejected);
        Assert.Null(result.Trade);
        Assert.Null(result.Position);
        Assert.Equal(0, result.Fees);
    }

    [Fact]
    public void RejectsUnsupportedExitAndInconsistentTimelines()
    {
        Assert.Throws<NotSupportedException>(() => Synthetic(Midnight + Minute, Options with { Exit = "unsupported" }));
        var trade = new Candle(Midnight, 100, 100, 100, 100);
        var mark = trade with { StartMs = Midnight + Minute };
        Assert.Throws<ArgumentException>(() => new PreparedReplay([trade], [mark],
            Midnight, Midnight + Minute, Midnight, Instrument, Options));
    }

    [Fact]
    public void SyntheticWindowMatchesManualCalculation() =>
        S01Fixture.VerifyWindow(TestFixtures.DirectoryFor("S01"), "synthetic");

    [Fact]
    public void SyntheticBenchmarkRejectsWrongExpectationBeforeTiming()
    {
        var catalog = BenchmarkCatalog.All().ToArray();
        Assert.Equal(11, catalog.Select(item => item.Method).Distinct().Count());
        var scenario = Assert.Single(catalog, item => item.Name == "S01-Synthetic");
        var expected = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(
            Path.Combine(scenario.Input.Directory, scenario.ColdExpectation!)))!;
        expected["totalNet"] = -1;
        var error = Assert.Throws<Xunit.Sdk.TrueException>(() => SimulatorBenchmarks.VerifySyntheticSeries(
            scenario.Environment["SIMULATOR_S01_FIXTURE"], System.Text.Json.JsonSerializer.SerializeToElement(expected)));
        Assert.Contains("result.totalNet", error.Message);
    }

    private static string? SolWindow => Environment.GetEnvironmentVariable("SIMULATOR_SOL_WINDOW");
    public static bool HasSolWindow => !string.IsNullOrWhiteSpace(SolWindow);

    [Fact(SkipUnless = nameof(HasSolWindow), Skip = "NEEDS_DATA: SIMULATOR_SOL_WINDOW")]
    [Trait("Profile", "Archive")]
    public void ArchivedSolWindow() => S01Fixture.VerifyWindow(SolWindow!, "sol-014");

    private static PreparedReplay Synthetic(long signalMs, ReplayOptions? options = null)
    {
        Candle[] candles =
        [
            new(Midnight, 99, 99, 99, 99),
            new(Midnight + Minute, 100, 101, 99, 100),
            new(Midnight + 2 * Minute, 101, 102, 100, 102),
        ];
        return new PreparedReplay(candles, candles, Midnight, Midnight + 3 * Minute,
            signalMs, Instrument, options ?? Options);
    }
}
