namespace Simulator.Core;

public static class ReplayEngine
{
    private readonly record struct Position(long EntryMs, double Cost, double Quantity, double EntryFee, double Funding = 0);

    public static ReplayResult Run(PreparedReplay input)
    {
        if (input.Signals.Length != 1)
            throw new ArgumentException("Для серии сигналов используйте RunSeries.", nameof(input));
        var series = RunSeries(input);
        var reason = series.Signals[0].Reason;
        return new ReplayResult(series.Trades.SingleOrDefault(), series.Position, series.Fees, series.TotalNet,
            reason == "next_open_outside_window", reason == "grid_rejected", series.Minutes)
            { Funding = series.Funding, FinalBudget = series.FinalBudget };
    }

    public static SeriesResult RunSeries(PreparedReplay input)
    {
        var trade = input.Trade;
        var mark = input.Mark;
        var instrument = input.Instrument;
        var options = input.Options;
        var side = options.Side == "LONG" ? 1 : -1;
        var signals = input.Signals;
        var outcomes = new List<SignalOutcome>(signals.Length);
        var minutes = new MinuteState[trade.Length];
        var trades = new List<ClosedTrade>();
        var missed = 0;
        var blocked = 0;
        Position? position = null;
        var fees = 0.0;
        var funding = 0.0;
        var budget = options.Budget;
        var realized = 0.0;
        var openNet = 0.0;

        void Enter(Candle candle)
        {
            var price = candle.Open * (1 + side * options.Slippage);
            if (price <= 0 || !double.IsFinite(price))
            {
                outcomes.Add(new(candle.StartMs, "grid_rejected"));
                return;
            }

            var quantity = FloorToStep(budget * options.Leverage / price, instrument.QuantityStep);
            var cost = price * quantity;
            if (!double.IsFinite(cost) || quantity <= 0 || quantity < instrument.MinimumQuantity || cost < instrument.MinimumNotional)
            {
                outcomes.Add(new(candle.StartMs, "grid_rejected"));
                return;
            }

            var fee = cost * options.TakerFee;
            position = new Position(candle.StartMs, cost, quantity, fee);
            fees += fee;
            outcomes.Add(new(candle.StartMs, "opened"));
        }

        if (!signals.IsEmpty && signals[0] == trade[0].StartMs)
            Enter(trade[0]);

        for (var i = 0; i < trade.Length; i++)
        {
            var candle = trade[i];
            var closeTime = candle.StartMs + PreparedReplay.MinuteMs;
            var markPrice = mark[i].Close;
            var tookProfit = false;
            if (position is { } active)
            {
                if (active.EntryMs < candle.StartMs && input.TryFunding(candle.StartMs, out var rate))
                {
                    var payment = -side * active.Quantity * mark[i].Open * rate;
                    active = active with { Funding = active.Funding + payment };
                    position = active;
                    funding += payment;
                }

                var target = RoundTake(active.Cost / active.Quantity * (1 + side * options.TakeProfit), instrument.PriceTick);
                if (side == 1 ? candle.High >= target : candle.Low <= target)
                {
                    var exitValue = active.Quantity * target;
                    var exitFee = exitValue * options.MakerFee;
                    var pricePnl = side * (exitValue - active.Cost);
                    var netBeforeFunding = pricePnl - (active.EntryFee + exitFee);
                    var net = netBeforeFunding + active.Funding;
                    realized += net;
                    fees += exitFee;
                    trades.Add(new ClosedTrade(active.EntryMs, closeTime, options.Side, "TP", 1,
                        active.Cost / active.Quantity, target, active.Quantity, pricePnl, active.EntryFee, exitFee, net) { Funding = active.Funding });
                    budget += Math.Max(0, netBeforeFunding) * options.Reinvest;
                    tookProfit = true;
                    position = null;
                }
            }

            if (outcomes.Count < signals.Length && closeTime == signals[outcomes.Count])
            {
                // A resting TP permits re-entry only if the next open is inside the window.
                if (position is not null)
                {
                    missed++;
                    outcomes.Add(new(closeTime, "position_open"));
                }
                else if (i == trade.Length - 1 && tookProfit)
                {
                    missed++;
                    blocked++;
                    outcomes.Add(new(closeTime, "same_bar_reentry_blocked"));
                }
                else if (i == trade.Length - 1)
                    outcomes.Add(new(closeTime, "next_open_outside_window"));
                else
                {
                    Enter(trade[i + 1]);
                    if (position is not null)
                        markPrice = mark[i + 1].Open;
                }
            }

            openNet = position is { } current ? MarkedNet(current, markPrice, options.TakerFee, side) : 0;
            minutes[i] = new MinuteState(closeTime, realized + openNet, realized, side * position?.Quantity ?? 0, markPrice)
                { Funding = funding, Budget = budget };
        }

        var open = position is { } left
            ? new OpenPosition(left.EntryMs, left.Cost / left.Quantity, left.Quantity, openNet)
                { EntryFee = left.EntryFee, Funding = left.Funding }
            : null;
        return new SeriesResult(options.Side, trades, outcomes, open, fees, realized, realized + openNet, minutes, missed, blocked)
            { Funding = funding, FinalBudget = budget };
    }

    private static double MarkedNet(Position position, double markPrice, double takerFee, int side)
    {
        var markValue = position.Quantity * markPrice;
        return side * (markValue - position.Cost) - position.EntryFee + position.Funding - markValue * takerFee;
    }

    // Python допускает погрешность в долях шага при сравнении с границей тика.
    private static double FloorToStep(double value, double step) => Math.Floor(value / step + 1e-9) * step;

    private static double RoundTake(double value, decimal tick) => Math.Round(FloorToStep(value, (double)tick), tick.Scale);
}
