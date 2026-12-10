using Simulator.Core;
using Xunit;

namespace Simulator.Core.Tests;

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
    public void Sol014MatchesPinnedPythonReplay()
    {
        S01Fixture.VerifyHashes();
        var input = S01Fixture.Prepare(S01Fixture.PathFor("sol-014-input.json"));
        ReplayComparison.Verify(S01Fixture.Expected, ReplayEngine.Run(input), input.Instrument);
    }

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
