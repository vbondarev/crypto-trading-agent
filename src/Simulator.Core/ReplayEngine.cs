namespace Simulator.Core;

public static class ReplayEngine
{
    private readonly record struct Position(long EntryMs, double Cost, double Quantity, double EntryFee);

    public static ReplayResult Run(PreparedReplay input)
    {
        var trade = input.Trade;
        var mark = input.Mark;
        var instrument = input.Instrument;
        var options = input.Options;
        var signal = input.SignalMs;
        var minutes = new MinuteState[trade.Length];
        ClosedTrade? closed = null;
        Position? position = null;
        var fees = 0.0;
        var realized = 0.0;
        var openNet = 0.0;
        var rejected = false;
        var deferred = false;

        void Enter(Candle candle)
        {
            var price = candle.Open;
            var quantity = FloorToStep(options.Budget * options.Leverage / price, instrument.QuantityStep);
            var cost = price * quantity;
            if (quantity <= 0 || quantity < instrument.MinimumQuantity || cost < instrument.MinimumNotional)
            {
                rejected = true;
                return;
            }

            var fee = cost * options.TakerFee;
            position = new Position(candle.StartMs, cost, quantity, fee);
            fees += fee;
        }

        if (signal == trade[0].StartMs)
            Enter(trade[0]);

        for (var i = 0; i < trade.Length; i++)
        {
            var candle = trade[i];
            var closeTime = candle.StartMs + PreparedReplay.MinuteMs;
            var markPrice = mark[i].Close;
            if (position is { } active)
            {
                var target = RoundTake(active.Cost / active.Quantity * (1 + options.TakeProfit), instrument.PriceTick);
                if (candle.High >= target)
                {
                    var exitValue = active.Quantity * target;
                    var exitFee = exitValue * options.MakerFee;
                    var pricePnl = exitValue - active.Cost;
                    realized = pricePnl - (active.EntryFee + exitFee);
                    fees += exitFee;
                    closed = new ClosedTrade(active.EntryMs, closeTime, "LONG", "TP", 1,
                        active.Cost / active.Quantity, target, active.Quantity, pricePnl, active.EntryFee, exitFee, realized);
                    position = null;
                }
            }

            if (closeTime == signal)
            {
                if (i == trade.Length - 1)
                    deferred = true;
                else
                {
                    Enter(trade[i + 1]);
                    if (position is not null)
                        markPrice = mark[i + 1].Open;
                }
            }

            openNet = position is { } current ? MarkedNet(current, markPrice, options.TakerFee) : 0;
            minutes[i] = new MinuteState(closeTime, realized + openNet, realized, position?.Quantity ?? 0, markPrice);
        }

        var open = position is { } left ? new OpenPosition(left.EntryMs, left.Cost / left.Quantity, left.Quantity, openNet) : null;
        return new ReplayResult(closed, open, fees, realized + openNet, deferred, rejected, minutes);
    }

    private static double MarkedNet(Position position, double markPrice, double takerFee)
    {
        var markValue = position.Quantity * markPrice;
        return markValue - position.Cost - position.EntryFee - markValue * takerFee;
    }

    // Python допускает погрешность в долях шага при сравнении с границей тика.
    private static double FloorToStep(double value, double step) => Math.Floor(value / step + 1e-9) * step;

    private static double RoundTake(double value, decimal tick) => Math.Round(FloorToStep(value, (double)tick), tick.Scale);
}
