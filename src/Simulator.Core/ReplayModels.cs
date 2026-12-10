namespace Simulator.Core;

public readonly record struct Candle(long StartMs, double Open, double High, double Low, double Close);

public sealed record InstrumentRules(decimal PriceTick, double QuantityStep, double MinimumQuantity, double MinimumNotional);

public sealed record ReplayOptions(double Budget, double Leverage, double MakerFee, double TakerFee, double TakeProfit,
    string Calculation = "Full Candle", string Side = "LONG", string Exit = "fixed", bool NextOpen = true,
    double FirstOrderOffset = 0, double? Stop = null, double Reinvest = 0, double Slippage = 0);

public sealed record ClosedTrade(long EntryMs, long ExitMs, string Side, string Reason, int FilledOrders,
    double EntryPrice, double ExitPrice, double Quantity, double PricePnl, double EntryFee, double ExitFee, double Net)
{
    public double Funding { get; init; }
}

public sealed record OpenPosition(long EntryMs, double EntryPrice, double Quantity, double Net)
{
    public double EntryFee { get; init; }
    public double Funding { get; init; }
}

public readonly record struct MinuteState(long TimeMs, double Equity, double Realized, double Quantity, double MarkPrice)
{
    public double Funding { get; init; }
    public double Budget { get; init; }
}

public sealed record ReplayResult(ClosedTrade? Trade, OpenPosition? Position, double Fees, double TotalNet,
    bool EntryDeferred, bool EntryRejected, IReadOnlyList<MinuteState> Minutes)
{
    public double Funding { get; init; }
    public double FinalBudget { get; init; }
}

public sealed record SignalOutcome(long TimeMs, string Reason);

public sealed record SeriesResult(string Side, IReadOnlyList<ClosedTrade> Trades, IReadOnlyList<SignalOutcome> Signals,
    OpenPosition? Position, double Fees, double Realized, double TotalNet, IReadOnlyList<MinuteState> Minutes,
    int Missed, int SameBarReentriesBlocked)
{
    public double Funding { get; init; }
    public double FinalBudget { get; init; }
}
