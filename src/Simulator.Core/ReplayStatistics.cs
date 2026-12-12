namespace Simulator.Core;

public enum ClosedBalanceRounding { Truncate, HalfUp }

public sealed record ReplayReportOptions(double MonthlyCapUsdt = 0, double PositiveGrossShare = 0,
    ClosedBalanceRounding Rounding = ClosedBalanceRounding.Truncate, bool TrackReferenceMpu = false);

public sealed record MinuteCloseMpuBasis(string LossUsdt, string PositionNotionalUsdt);
public sealed record ReplayTradeStatistics(double Notional, double Fees, double TradeMpu);
public sealed record ReplayAddProtection(double? OrdinaryStop, double? BreakEven);
public readonly record struct ReplayEquityPoint(long TimeMs, double Realized, double OpenNet, double TotalNet, double Budget);
public sealed record ClosedBalanceStatistics(double DrawdownUsdt, double DisplayDrawdownUsdt, double DisplayNetUsdt);

public sealed record ReplayStatistics(double EquityDrawdown, double TradeMpu, double NetMarkMpu, double MinuteCloseMpu,
    double MaxNotional, double OccupiedPercent, int Wins, int MaxLosingStreak, double MaxHours, int StopExits,
    int RawEntrySignals, double PlatformClosedNet, double OpenDealFees, double PlatformHeaderNet,
    double? ProfitFactor, double ServiceFee, double EconomicNet, ClosedBalanceStatistics ClosedBalance,
    double? OpenTradeMpu, MinuteCloseMpuBasis? MinuteCloseBasis)
{
    public VelesTickOpenMpu? VelesOpenMpu { get; init; }
}

public sealed record ReplayReport(SeriesResult Replay, ReplayStatistics Statistics, IReadOnlyList<ReplayTradeStatistics> Trades,
    IReadOnlyList<long> EntrySignals, long StartMs, long EndMs, InstrumentRules Instrument, ReplayOptions Options,
    IReadOnlyList<ReplayAddProtection> RejectedAddProtections, IReadOnlyList<ReplayEquityPoint> EquityCurve)
{
    public IReadOnlyList<GridEvent>? TickTrace { get; init; }
}

internal sealed class ReplayStatisticsCollector
{
    private readonly bool trackReferenceMpu;
    private readonly int side;
    private readonly double quantityStep;
    private readonly ReplayDecimal exactQuantityStep;
    private readonly ReplayDecimal marketFactor;
    private readonly ReplayDecimal decimalSide;
    private readonly List<ReplayTradeStatistics> trades = [];
    private readonly List<ReplayAddProtection> rejectedAddProtections = [];
    private readonly List<ReplayEquityPoint> curve = [];
    private readonly Action<MinuteCloseMpuBasis>? observeClosedMinuteMpu;
    private double peak, drawdown, tradeMpu, netMarkMpu, minuteCloseMpu, maximumNotional;
    private double positionMpu, partialGross;
    private int occupied, entrySignals;
    private ReplayDecimal quantity, notional, partialGrossExact, fullQuantity, fullNotional, worstLoss, worstNotional;
    private ReplayDecimal tradeWorstLoss, tradeWorstNotional;

    internal ReplayStatisticsCollector(InstrumentRules instrument, double slippage, int side, bool trackReferenceMpu,
        Action<MinuteCloseMpuBasis>? observeClosedMinuteMpu = null)
    {
        this.side = side;
        this.observeClosedMinuteMpu = observeClosedMinuteMpu;
        this.trackReferenceMpu = trackReferenceMpu;
        if (trackReferenceMpu)
        {
            quantityStep = instrument.QuantityStep;
            exactQuantityStep = ReplayDecimal.FromDouble(quantityStep);
            decimalSide = new(side, 0);
            marketFactor = new ReplayDecimal(1, 0) + decimalSide * ReplayDecimal.FromDouble(slippage);
        }
    }

    internal void OnEntrySignal() => entrySignals++;
    internal void OnOccupied() => occupied++;
    internal void OnRejectedAdd(double? ordinaryStop, double? breakEven) =>
        rejectedAddProtections.Add(new(ordinaryStop, breakEven));

    internal void OnOpen(double price, double filled, double? marketReference)
    {
        positionMpu = partialGross = 0;
        quantity = notional = partialGrossExact = fullQuantity = fullNotional = default;
        tradeWorstLoss = tradeWorstNotional = default;
        OnFill(price, filled, marketReference);
    }

    internal void OnFill(double price, double filled, double? marketReference)
    {
        if (!trackReferenceMpu)
        {
            return;
        }

        var exact = Lots(filled);
        var fill = marketReference is { } reference
            ? ReplayDecimal.FromDouble(reference) * marketFactor : ReplayDecimal.FromDouble(price);
        var cost = fill * exact;
        quantity += exact;
        notional += cost;
        fullQuantity += exact;
        fullNotional += cost;
    }

    internal void OnPartial(double exitPrice, double filled, double gross)
    {
        partialGross += gross;
        if (!trackReferenceMpu)
        {
            return;
        }

        var exact = Lots(filled);
        var cost = notional * exact / quantity;
        partialGrossExact += decimalSide * (ReplayDecimal.FromDouble(exitPrice) * exact - cost);
        quantity -= exact;
        notional -= cost;
    }

    internal void OnClose(double cost, double fees)
    {
        trades.Add(new(cost, fees, -positionMpu));
        observeClosedMinuteMpu?.Invoke(new(tradeWorstLoss.ToString(), tradeWorstNotional.ToString()));
    }

    internal void OnPeak(double equity) => peak = Math.Max(peak, equity);

    internal void OnEquity(double equity)
    {
        OnPeak(equity);
        drawdown = Math.Max(drawdown, peak - equity);
    }

    internal void OnCurve(long time, double realized, double openNet, double budget) =>
        curve.Add(new(time, realized, openNet, realized + openNet, budget));

    internal void OnCost(double cost) => maximumNotional = Math.Max(maximumNotional, cost);

    internal void OnRisk(double grossPnl, double netMark, double partialNet, double realized, double cost)
    {
        positionMpu = Math.Min(positionMpu, grossPnl + partialGross);
        tradeMpu = Math.Min(tradeMpu, positionMpu);
        netMarkMpu = Math.Min(netMarkMpu, netMark + partialNet);
        drawdown = Math.Max(drawdown, peak - (realized + netMark));
        OnCost(cost);
    }

    internal void OnMinuteClose(double tradeClose, double gross, bool shortBreakEven)
    {
        minuteCloseMpu = Math.Min(minuteCloseMpu, gross + partialGross);
        if (!trackReferenceMpu)
        {
            return;
        }

        var price = ReplayDecimal.FromDouble(tradeClose);
        var loss = decimalSide * (notional - quantity * price) - partialGrossExact;
        var cost = notional;
        if (shortBreakEven)
        {
            var fullLoss = fullQuantity * price - fullNotional;
            if (fullLoss.CompareTo(loss) > 0)
            {
                (loss, cost) = (fullLoss, fullNotional);
            }
        }
        if (loss.CompareTo(worstLoss) > 0)
        {
            (worstLoss, worstNotional) = (loss, cost);
        }

        if (observeClosedMinuteMpu is not null && loss.CompareTo(tradeWorstLoss) > 0)
        {
            (tradeWorstLoss, tradeWorstNotional) = (loss, cost);
        }
    }

    internal ReplayReport Complete(PreparedReplay input, SeriesResult replay, ReplayReportOptions options)
    {
        var statistics = CompleteStatistics(replay, options);
        var minutes = replay.Minutes;
        return new(replay, statistics, trades.AsReadOnly(), Array.AsReadOnly(input.Signals.ToArray()),
            minutes[0].TimeMs - PreparedReplay.MinuteMs, minutes[^1].TimeMs, input.Instrument, input.Options,
            rejectedAddProtections.AsReadOnly(), curve.AsReadOnly());
    }

    private ReplayStatistics CompleteStatistics(SeriesResult replay, ReplayReportOptions options)
    {
        var net = new CompensatedSum();
        var positive = new CompensatedSum();
        var negative = new CompensatedSum();
        var closedFees = new CompensatedSum();
        var billed = new Dictionary<(int Year, int Month), double>();
        var wins = 0;
        var streak = 0;
        var maxStreak = 0;
        var stops = 0;
        var maxHours = 0.0;
        for (var i = 0; i < replay.Trades.Count; i++)
        {
            var trade = replay.Trades[i];
            var platform = trade.Net - trade.Funding;
            net.Add(platform);
            positive.Add(Math.Max(0, platform));
            negative.Add(Math.Max(0, -platform));
            closedFees.Add(trades[i].Fees);
            wins += trade.Net > 0 ? 1 : 0;
            streak = trade.Net < 0 ? streak + 1 : 0;
            maxStreak = Math.Max(streak, maxStreak);
            stops += trade.Reason is "STOP" or "BREAK_EVEN" or "SIGNAL_STOP" ? 1 : 0;
            maxHours = Math.Max(maxHours, (trade.ExitMs - trade.EntryMs) / 3_600_000.0);
            var utc = DateTimeOffset.FromUnixTimeMilliseconds(trade.ExitMs);
            var month = (utc.Year, utc.Month);
            var paid = billed.GetValueOrDefault(month);
            billed[month] = paid + Math.Min(Math.Max(0, options.MonthlyCapUsdt - paid),
                options.PositiveGrossShare * Math.Max(0, trade.PricePnl));
        }

        var sum = new CompensatedSum();
        foreach (var fee in billed.Values)
        {
            sum.Add(fee);
        }

        var openFees = replay.Position is null ? 0 : replay.Fees - closedFees.Value;
        var profitFactor = negative.Value == 0 ? (double?)null : positive.Value / negative.Value;
        return new(drawdown, -tradeMpu, -netMarkMpu, -minuteCloseMpu, maximumNotional,
            (double)occupied / replay.Minutes.Count * 100, wins, maxStreak, maxHours, stops, entrySignals,
            net.Value, openFees, net.Value - openFees, profitFactor, sum.Value, replay.TotalNet - sum.Value,
            CalculateBalance(replay.Trades, options.Rounding), replay.Position is null ? null : -positionMpu,
            trackReferenceMpu ? new(worstLoss.ToString(), worstNotional.ToString()) : null);
    }

    internal static ClosedBalanceStatistics CalculateBalance(IReadOnlyList<ClosedTrade> trades, ClosedBalanceRounding rounding)
    {
        ArgumentNullException.ThrowIfNull(trades);
        var midpoint = rounding switch
        {
            ClosedBalanceRounding.Truncate => MidpointRounding.ToZero,
            ClosedBalanceRounding.HalfUp => MidpointRounding.AwayFromZero,
            _ => throw new ArgumentOutOfRangeException(nameof(rounding)),
        };
        ReplayDecimal balance = default, peak = default, max = default;
        ReplayDecimal ui = default, uiPeak = default, uiMax = default;
        foreach (var trade in trades.OrderBy(t => t.ExitMs).ThenBy(t => t.EntryMs))
        {
            var amount = ReplayDecimal.FromDouble(trade.Net - trade.Funding);
            Accumulate(amount, ref balance, ref peak, ref max);
            Accumulate(amount.Quantize(-12, MidpointRounding.ToEven).Quantize(-2, midpoint), ref ui, ref uiPeak, ref uiMax);
        }
        return new(max.ToDouble(), uiMax.ToDouble(), ui.ToDouble());
    }

    internal static void Accumulate(ReplayDecimal amount, ref ReplayDecimal balance, ref ReplayDecimal peak, ref ReplayDecimal max)
    {
        balance += amount;
        if (balance.CompareTo(peak) > 0)
        {
            peak = balance;
        }

        var drawdown = peak - balance;
        if (drawdown.CompareTo(max) > 0)
        {
            max = drawdown;
        }
    }

    private ReplayDecimal Lots(double filled) =>
        new ReplayDecimal(new System.Numerics.BigInteger(Math.Round(filled / quantityStep)), 0) * exactQuantityStep;
}
