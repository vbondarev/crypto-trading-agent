namespace Simulator.Core;

public readonly record struct Candle(long StartMs, double Open, double High, double Low, double Close);

public sealed record InstrumentRules(decimal PriceTick, double QuantityStep, double MinimumQuantity, double MinimumNotional)
{
    public int? PriceScale { get; init; }
}

public sealed record GridOptions(double[] Offsets, double[] Weights, string Mode = "SIMPLE",
    bool OneFill = false, int? MaxRestingLimits = null, double? PullUp = null,
    string LimitEntryPriority = "pull_up", string? LimitRounding = null, bool AllowEntryOnExitBar = false);

public sealed record PendingEntry(long SignalMs, double Reference, double LimitPrice, double Quantity, double? PullUpPrice);

public sealed record GridRejection(long TimeMs, int Order, double Quantity);

public sealed record GridEvent(string Kind, long TimeMs, int? Order = null, double? RawPrice = null,
    double? Price = null, double? Quantity = null, double? Fee = null, double? Reference = null,
    bool? Rejected = null, string? Decision = null, bool? Ambiguous = null, long? SignalMs = null,
    long? BarStartMs = null, double? PullUpPrice = null, double? FundingPayment = null);

public sealed record ReplayOptions(double Budget, double Leverage, double MakerFee, double TakerFee, double TakeProfit,
    string Calculation = "Full Candle", string Side = "LONG", string Exit = "fixed", bool NextOpen = true,
    double FirstOrderOffset = 0, double? Stop = null, double Reinvest = 0, double Slippage = 0)
{
    public GridOptions? Grid { get; init; }
}

public sealed record ClosedTrade(long EntryMs, long ExitMs, string Side, string Reason, int FilledOrders,
    double EntryPrice, double ExitPrice, double Quantity, double PricePnl, double EntryFee, double ExitFee, double Net)
{
    public double Funding { get; init; }
}

public sealed record OpenPosition(long EntryMs, double EntryPrice, double Quantity, double Net)
{
    public double EntryFee { get; init; }
    public double Funding { get; init; }
    public int FilledOrders { get; init; } = 1;
    public double? NextOrderPrice { get; init; }
    public int ActiveOrders { get; init; }
}

public readonly record struct MinuteState(long TimeMs, double Equity, double Realized, double Quantity, double MarkPrice)
{
    public double Funding { get; init; }
    public double Budget { get; init; }
    public int FilledOrders { get; init; }
    public int ActiveOrders { get; init; }
}

public sealed record ReplayResult(ClosedTrade? Trade, OpenPosition? Position, double Fees, double TotalNet,
    bool EntryDeferred, bool EntryRejected, IReadOnlyList<MinuteState> Minutes)
{
    public double Funding { get; init; }
    public double FinalBudget { get; init; }
    public PendingEntry? Pending { get; init; }
    public int PullUpCancellations { get; init; }
    public int AmbiguousLimitEntries { get; init; }
    public IReadOnlyList<GridRejection> RejectedOrders { get; init; } = [];
}

public sealed record SignalOutcome(long TimeMs, string Reason);

public sealed record SeriesResult(string Side, IReadOnlyList<ClosedTrade> Trades, IReadOnlyList<SignalOutcome> Signals,
    OpenPosition? Position, double Fees, double Realized, double TotalNet, IReadOnlyList<MinuteState> Minutes,
    int Missed, int SameBarReentriesBlocked)
{
    public double Funding { get; init; }
    public double FinalBudget { get; init; }
    public PendingEntry? Pending { get; init; }
    public int PullUpCancellations { get; init; }
    public int AmbiguousLimitEntries { get; init; }
    public IReadOnlyList<GridRejection> RejectedOrders { get; init; } = [];
}
