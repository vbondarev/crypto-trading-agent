namespace Simulator.Core;

public static class ReplayEngine
{
    private readonly record struct Position(ReplayGrid Plan, long EntryMs, long FundingSince, double Cost,
        double Quantity, double EntryFee, int Filled, int ActiveEnd, double Funding = 0)
    {
        internal double Average => Cost / Quantity;
    }

    public static ReplayResult Run(PreparedReplay input)
    {
        if (input.Signals.Length != 1)
            throw new ArgumentException("Для серии сигналов используйте RunSeries.", nameof(input));
        var series = RunSeries(input);
        var reason = series.Signals.Count == 0 ? null : series.Signals[0].Reason;
        return new ReplayResult(series.Trades.SingleOrDefault(), series.Position, series.Fees, series.TotalNet,
            reason == "next_open_outside_window", reason == "grid_rejected", series.Minutes)
        {
            Funding = series.Funding, FinalBudget = series.FinalBudget, Pending = series.Pending,
            PullUpCancellations = series.PullUpCancellations, AmbiguousLimitEntries = series.AmbiguousLimitEntries,
            RejectedOrders = series.RejectedOrders,
        };
    }

    public static SeriesResult RunSeries(PreparedReplay input) => RunSeries(input, null);

    public static SeriesResult RunSeries(PreparedReplay input, Action<GridEvent>? observe)
    {
        var trade = input.Trade;
        var mark = input.Mark;
        var instrument = input.Instrument;
        var options = input.Options;
        var grid = input.Grid;
        var side = options.Side == "LONG" ? 1 : -1;
        var fullCandle = options.Calculation == "Full Candle";
        var limitEntry = options.FirstOrderOffset > 0;
        var signals = input.Signals;
        var signalIndex = 0;
        var outcomes = new List<SignalOutcome>(signals.Length);
        var minutes = new MinuteState[trade.Length];
        var trades = new List<ClosedTrade>();
        var rejections = new List<GridRejection>();
        var missed = 0;
        var blocked = 0;
        var cancellations = 0;
        var ambiguous = 0;
        Position? position = null;
        ReplayGrid? pending = null;
        var fees = 0.0;
        var funding = 0.0;
        var budget = options.Budget;
        var realized = 0.0;
        var openNet = 0.0;

        int Activate(int filled, int orderCount) =>
            filled + Math.Min(grid.MaxRestingLimits ?? orderCount, orderCount - filled);

        void Open(ReplayGrid plan, long stamp, long barStart, bool limit)
        {
            var order = plan.Orders[0];
            var cost = order.Price * order.Quantity;
            var fee = cost * (limit ? options.MakerFee : options.TakerFee);
            var activeEnd = limit ? Activate(0, plan.Orders.Length) : Activate(1, plan.Orders.Length);
            position = new(plan, stamp, limit ? barStart : stamp, cost, order.Quantity, fee, 1, activeEnd);
            fees += fee;
            observe?.Invoke(new("fill", stamp, 0, Price: order.Price, Quantity: order.Quantity, Fee: fee,
                Decision: limit ? "limit" : "market", SignalMs: plan.SignalMs, BarStartMs: barStart));
        }

        bool Place(long stamp, double reference)
        {
            var plan = ReplayGrid.Plan(stamp, reference, budget, side, fullCandle, options, grid, instrument);
            var rejected = false;
            for (var k = 0; k < plan.Orders.Length; k++)
            {
                var order = plan.Orders[k];
                observe?.Invoke(new("plan", stamp, k, order.RawPrice, order.Price, order.Quantity,
                    Reference: reference, Rejected: order.Rejected));
                if (!order.Rejected)
                    continue;
                rejected = true;
                rejections.Add(new(stamp, k, order.Quantity));
            }
            if (rejected)
            {
                outcomes.Add(new(stamp, "grid_rejected"));
                return false;
            }
            if (limitEntry)
            {
                pending = plan;
                outcomes.Add(new(stamp, "limit_entry_submitted"));
                observe?.Invoke(new("placed", stamp, Price: plan.Orders[0].Price, Quantity: plan.Orders[0].Quantity,
                    Reference: plan.Reference, PullUpPrice: plan.PullUpPrice));
                return false;
            }

            Open(plan, stamp, options.NextOpen ? stamp : stamp - PreparedReplay.MinuteMs, limit: false);
            outcomes.Add(new(stamp, "opened"));
            return true;
        }

        double Target(Position active) =>
            ReplayGrid.RoundPrice(active.Average * (1 + side * options.TakeProfit), instrument.PriceTick);

        void Exit(Position active, double target, long close, long barStart, string phase)
        {
            var exitValue = active.Quantity * target;
            var exitFee = exitValue * options.MakerFee;
            var pricePnl = side * (exitValue - active.Cost);
            var netBeforeFunding = pricePnl - (active.EntryFee + exitFee);
            var net = netBeforeFunding + active.Funding;
            realized += net;
            fees += exitFee;
            trades.Add(new(active.EntryMs, close, options.Side, "TP", active.Filled,
                active.Average, target, active.Quantity, pricePnl, active.EntryFee, exitFee, net) { Funding = active.Funding });
            budget += Math.Max(0, netBeforeFunding) * options.Reinvest;
            position = null;
            observe?.Invoke(new("take", close, Price: target, Quantity: active.Quantity, Fee: exitFee,
                Decision: phase, SignalMs: active.Plan.SignalMs, BarStartMs: barStart));
        }

        if (!signals.IsEmpty && signals[0] == trade[0].StartMs)
        {
            signalIndex++;
            if (fullCandle && options.NextOpen && !limitEntry)
                Place(signals[0], trade[0].Open);
        }

        for (var i = 0; i < trade.Length; i++)
        {
            var candle = trade[i];
            var close = candle.StartMs + PreparedReplay.MinuteMs;
            var markPrice = mark[i].Close;
            var adverse = side == 1 ? candle.Low : candle.High;
            var favorable = side == 1 ? candle.High : candle.Low;
            var tookProfit = false;
            var filledLimit = false;
            if (position is { } held && held.FundingSince < candle.StartMs
                && input.TryFunding(candle.StartMs, out var rate))
            {
                var payment = -side * held.Quantity * mark[i].Open * rate;
                position = held with { Funding = held.Funding + payment };
                funding += payment;
                observe?.Invoke(new("funding", candle.StartMs, Price: mark[i].Open, Quantity: held.Quantity,
                    SignalMs: held.Plan.SignalMs, BarStartMs: candle.StartMs, FundingPayment: payment));
            }

            if (pending is { } waiting)
            {
                var (decision, uncertain) = waiting.Check(candle, side, fullCandle, grid.LimitEntryPriority);
                if (uncertain)
                    ambiguous++;
                observe?.Invoke(new("limit", close, Decision: decision, Ambiguous: uncertain,
                    SignalMs: waiting.SignalMs, BarStartMs: candle.StartMs));
                if (decision == "pull_up")
                {
                    cancellations++;
                    pending = null;
                }
                else if (decision == "fill")
                {
                    Open(waiting, close, candle.StartMs, limit: true);
                    filledLimit = true;
                    pending = null;
                }
            }

            if (position is { } atOpen && !filledLimit)
            {
                var target = Target(atOpen);
                var addHasPriority = fullCandle && atOpen.Filled < atOpen.ActiveEnd
                    && side * (adverse - atOpen.Plan.Orders[atOpen.Filled].Price) <= 0;
                if (side * (candle.Open - target) >= 0 && !addHasPriority)
                {
                    Exit(atOpen, target, close, candle.StartMs, "open");
                    tookProfit = true;
                }
            }

            if (position is { } active)
            {
                var adds = 0;
                while (active.Filled < active.ActiveEnd && !(grid.OneFill && (adds != 0 || filledLimit)))
                {
                    var order = active.Plan.Orders[active.Filled];
                    if (side * (adverse - order.Price) > 0)
                        break;
                    var cost = order.Price * order.Quantity;
                    var fee = cost * options.MakerFee;
                    observe?.Invoke(new("fill", close, active.Filled, Price: order.Price, Quantity: order.Quantity,
                        Fee: fee, Decision: "add", SignalMs: active.Plan.SignalMs, BarStartMs: candle.StartMs));
                    active = active with
                    {
                        Cost = active.Cost + cost, Quantity = active.Quantity + order.Quantity,
                        EntryFee = active.EntryFee + fee, Filled = active.Filled + 1,
                    };
                    adds++;
                    fees += fee;
                }

                if (adds != 0 || filledLimit)
                    active = active with { ActiveEnd = Activate(active.Filled, active.Plan.Orders.Length) };
                position = active;

                if (adds == 0 && (fullCandle || !filledLimit))
                {
                    var target = Target(active);
                    if (side * (favorable - target) >= 0)
                    {
                        Exit(active, target, close, candle.StartMs, "range");
                        tookProfit = true;
                    }
                }
            }

            if (signalIndex < signals.Length && close == signals[signalIndex])
            {
                signalIndex++;
                var hasNextOpen = i + 1 < trade.Length;
                var entryAfterTake = fullCandle && options.NextOpen && hasNextOpen && !limitEntry && tookProfit;
                if (position is not null || pending is not null)
                {
                    missed++;
                    outcomes.Add(new(close, position is not null ? "position_open" : "limit_entry_pending"));
                }
                else if (tookProfit && !grid.AllowEntryOnExitBar && !entryAfterTake)
                {
                    missed++;
                    blocked++;
                    outcomes.Add(new(close, "same_bar_reentry_blocked"));
                }
                else if (options.NextOpen && !hasNextOpen)
                    outcomes.Add(new(close, "next_open_outside_window"));
                else if (Place(close, options.NextOpen ? trade[i + 1].Open : candle.Close) && options.NextOpen)
                    markPrice = mark[i + 1].Open;
            }

            openNet = position is { } current ? MarkedNet(current, markPrice, options.TakerFee, side) : 0;
            minutes[i] = new MinuteState(close, realized + openNet, realized, side * position?.Quantity ?? 0, markPrice)
            {
                Funding = funding, Budget = budget, FilledOrders = position?.Filled ?? 0,
                ActiveOrders = position is { } p ? p.ActiveEnd - p.Filled : 0,
            };
        }

        var open = position is { } left
            ? new OpenPosition(left.EntryMs, left.Average, left.Quantity, openNet)
            {
                EntryFee = left.EntryFee, Funding = left.Funding, FilledOrders = left.Filled,
                NextOrderPrice = left.Filled < left.Plan.Orders.Length ? left.Plan.Orders[left.Filled].Price : null,
                ActiveOrders = left.ActiveEnd - left.Filled,
            }
            : null;
        return new SeriesResult(options.Side, trades, outcomes, open, fees, realized, realized + openNet, minutes, missed, blocked)
        {
            Funding = funding, FinalBudget = budget, Pending = pending?.Pending, PullUpCancellations = cancellations,
            AmbiguousLimitEntries = ambiguous, RejectedOrders = rejections,
        };
    }

    private static double MarkedNet(Position position, double markPrice, double takerFee, int side)
    {
        var markValue = position.Quantity * markPrice;
        return side * (markValue - position.Cost) - position.EntryFee + position.Funding - markValue * takerFee;
    }
}
