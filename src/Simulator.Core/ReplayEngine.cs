namespace Simulator.Core;

public static class ReplayEngine
{
    private readonly record struct Position(ReplayGrid Plan, long EntryMs, long FundingSince, double Cost,
        double Quantity, double EntryFee, int Filled, int ActiveEnd, double LastFill,
        double Funding = 0, bool TakeSignalBlocked = false)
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
            RejectedOrders = series.RejectedOrders, DeferredActions = series.DeferredActions,
            SignalExitCancellations = series.SignalExitCancellations, RejectedAdds = series.RejectedAdds,
            BlockedTakeSignals = series.BlockedTakeSignals, StopsAfterBlockedTake = series.StopsAfterBlockedTake,
            SignalStopExits = series.SignalStopExits,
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
        var signalGrid = grid.Mode == "SIGNAL";
        var fixedTake = options.Exit == "fixed";
        var lastFillStop = signalGrid || options.StopBasis == "last_fill_percent";
        var signals = input.Signals;
        var signalIndex = 0;
        var outcomes = new List<SignalOutcome>(signals.Length);
        var minutes = new MinuteState[trade.Length];
        var trades = new List<ClosedTrade>();
        var rejections = new List<GridRejection>();
        var addRejections = new List<SignalAddRejection>();
        var deferrals = new List<DeferredAction>();
        var signalCancellations = new List<PendingCancellation>();
        var blockedTakes = 0;
        var stopsAfterBlockedTake = 0;
        var signalStopExits = 0;
        var missed = 0;
        var blocked = 0;
        var cancellations = 0;
        var ambiguous = 0;
        Position? position = null;
        ReplayGrid? pending = null;
        (long Time, double Price)? openingAdd = null;
        long? lastFunding = null;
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
            var activeEnd = limit ? signalGrid ? 1 : Activate(0, plan.Orders.Length) : Activate(1, plan.Orders.Length);
            position = new(plan, stamp, limit ? barStart : stamp, cost, order.Quantity, fee, 1, activeEnd, order.Price);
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

        double? StopLevel(Position active)
        {
            if (options.Stop is not { } stop || active.Filled != active.Plan.Orders.Length)
                return null;
            var raw = lastFillStop ? active.LastFill * (1 - side * stop)
                : active.Plan.Orders[0].Price * (1 - side * (grid.Offsets[^1] + stop));
            return ReplayGrid.RoundPrice(raw, instrument.PriceTick);
        }

        void SettleFunding(long stamp, double markOpen)
        {
            if (position is not { } held || held.FundingSince >= stamp || lastFunding == stamp
                || !input.TryFunding(stamp, out var rate))
                return;
            var payment = -side * held.Quantity * markOpen * rate;
            position = held with { Funding = held.Funding + payment };
            funding += payment;
            lastFunding = stamp;
            observe?.Invoke(new("funding", stamp, Price: markOpen, Quantity: held.Quantity,
                SignalMs: held.Plan.SignalMs, BarStartMs: stamp, FundingPayment: payment));
        }

        bool ApplySignalAdd(long stamp, double reference)
        {
            if (position is not { } active || active.Filled >= active.ActiveEnd)
                return false;
            var order = active.Plan.Orders[active.Filled];
            var price = reference * (1 + side * options.Slippage);
            var quantity = price > 0 ? ReplayGrid.Step(order.Allocation / price, instrument.QuantityStep, up: false) : 0;
            var notional = price * quantity;
            var quantityFailed = quantity < instrument.MinimumQuantity;
            var notionalFailed = notional < instrument.MinimumNotional || price <= 0 || !double.IsFinite(notional);
            if (quantityFailed || notionalFailed)
            {
                addRejections.Add(new(stamp, active.Filled, order.Price, price, quantity, notional, quantityFailed, notionalFailed));
                return false;
            }

            var fee = notional * options.TakerFee;
            var filled = active.Filled + 1;
            position = active with
            {
                Quantity = active.Quantity + quantity, Cost = active.Cost + notional, EntryFee = active.EntryFee + fee,
                Filled = filled, ActiveEnd = Activate(filled, active.Plan.Orders.Length), LastFill = price,
            };
            fees += fee;
            observe?.Invoke(new("fill", stamp, active.Filled, Price: price, Quantity: quantity, Fee: fee,
                Decision: "signal_add", SignalMs: active.Plan.SignalMs,
                BarStartMs: options.NextOpen ? stamp : stamp - PreparedReplay.MinuteMs));
            return true;
        }

        void Exit(Position active, double target, long close, long barStart, string phase, string reason = "TP")
        {
            var exitValue = active.Quantity * target;
            var exitFee = exitValue * (reason == "TP" ? options.MakerFee : options.TakerFee);
            var pricePnl = side * (exitValue - active.Cost);
            var netBeforeFunding = pricePnl - (active.EntryFee + exitFee);
            var net = netBeforeFunding + active.Funding;
            realized += net;
            fees += exitFee;
            trades.Add(new(active.EntryMs, close, options.Side, reason, active.Filled,
                active.Average, target, active.Quantity, pricePnl, active.EntryFee, exitFee, net) { Funding = active.Funding });
            budget += Math.Max(0, netBeforeFunding) * options.Reinvest;
            position = null;
            if (reason == "SIGNAL_STOP") signalStopExits++;
            if (reason is "STOP" or "SIGNAL_STOP" && active.TakeSignalBlocked) stopsAfterBlockedTake++;
            observe?.Invoke(new(reason == "TP" ? "take" : "exit", close, Price: target, Quantity: active.Quantity, Fee: exitFee,
                Decision: reason == "TP" ? phase : reason, SignalMs: active.Plan.SignalMs,
                BarStartMs: options.NextOpen && reason is "SIGNAL" or "SIGNAL_STOP" ? close : barStart));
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
            string? exitReason = null;
            var filledLimit = false;
            var hasNextOpen = i + 1 < trade.Length;
            double? market = options.NextOpen ? hasNextOpen ? trade[i + 1].Open : null : candle.Close;
            var profitSignal = !fixedTake && input.HasExit(close);
            SettleFunding(candle.StartMs, mark[i].Open);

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

            if (position is { } atOpen && !filledLimit && fixedTake)
            {
                var target = Target(atOpen);
                var addHasPriority = fullCandle && !signalGrid && atOpen.Filled < atOpen.ActiveEnd
                    && side * (adverse - atOpen.Plan.Orders[atOpen.Filled].Price) <= 0;
                var stopAtOpen = !options.StopClose && StopLevel(atOpen) is { } openingStop
                    && side * (candle.Open - openingStop) <= 0;
                if (side * (candle.Open - target) >= 0 && !addHasPriority && !stopAtOpen)
                {
                    Exit(atOpen, target, close, candle.StartMs, "open");
                    exitReason = "TP";
                }
            }

            var adds = 0;
            if (openingAdd is { } queued)
            {
                openingAdd = null;
                if (ApplySignalAdd(queued.Time, queued.Price)) adds = 1;
            }
            if (position is { } active)
            {
                while (!signalGrid && active.Filled < active.ActiveEnd && !(grid.OneFill && (adds != 0 || filledLimit)))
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
                        EntryFee = active.EntryFee + fee, Filled = active.Filled + 1, LastFill = order.Price,
                    };
                    adds++;
                    fees += fee;
                }

                if (adds != 0 || filledLimit)
                    active = active with { ActiveEnd = Activate(active.Filled, active.Plan.Orders.Length) };
                position = active;
                var stop = StopLevel(active);
                var stopHit = stop is { } level && side * ((options.StopClose ? candle.Close : adverse) - level) <= 0;
                if (options.Stop is not null)
                    observe?.Invoke(new("stop_level", close, Price: stop,
                        Decision: lastFillStop ? "last_fill_percent" : "anchor_additive", SignalMs: active.Plan.SignalMs,
                        BarStartMs: candle.StartMs) { StopHit = stopHit });

                const double thresholdTolerance = 1e-12;
                var move = side * (candle.Close / active.Average - 1);
                var signalStopHit = options.SignalStop is { } protection && input.HasStop(close)
                    && (protection.Offset is not { } offset || (offset < 0
                        ? move <= offset + thresholdTolerance
                        : move >= offset - thresholdTolerance));
                double? fill = null;
                var exitDeferred = false;
                var exitFactor = 1 - side * options.Slippage;

                if (stopHit)
                {
                    var raw = options.StopClose ? candle.Close : side == 1
                        ? Math.Min(candle.Open, stop!.Value) : Math.Max(candle.Open, stop!.Value);
                    fill = raw * exitFactor;
                    exitReason = "STOP";
                }
                else if (signalStopHit && market is { } stopMarket)
                {
                    fill = stopMarket * exitFactor;
                    exitReason = "SIGNAL_STOP";
                }
                else if (fixedTake && adds == 0 && (fullCandle || !filledLimit))
                {
                    var target = Target(active);
                    if (side * (favorable - target) >= 0)
                    {
                        fill = target;
                        exitReason = "TP";
                    }
                }
                else if (profitSignal && !signalStopHit)
                {
                    if (options.SignalTakeThreshold is { } gate && move < gate - thresholdTolerance)
                    {
                        blockedTakes++;
                        position = active with { TakeSignalBlocked = true };
                    }
                    else if (market is { } exitMarket)
                    {
                        fill = exitMarket * exitFactor;
                        exitReason = "SIGNAL";
                    }
                    else
                    {
                        deferrals.Add(new(close, "signal_take_profit"));
                        exitDeferred = true;
                    }
                }

                if (fill is { } execution)
                {
                    if (options.NextOpen && exitReason is "SIGNAL" or "SIGNAL_STOP")
                        SettleFunding(close, mark[i + 1].Open);
                    Exit(position!.Value, execution, close, candle.StartMs, "range", exitReason!);
                }
                else
                {
                    if (signalStopHit && market is null)
                    {
                        deferrals.Add(new(close, "signal_stop"));
                        exitDeferred = true;
                    }
                    if (signalGrid && !exitDeferred && !filledLimit && input.HasAdd(close)
                        && active.Filled < active.ActiveEnd && side * (candle.Close - active.Plan.Orders[active.Filled].Price) <= 0)
                    {
                        if (market is not { } addMarket)
                            deferrals.Add(new(close, "signal_add"));
                        else if (options.NextOpen && fixedTake && side * (addMarket - Target(active)) >= 0)
                            openingAdd = (close, addMarket);
                        else
                        {
                            if (options.NextOpen)
                            {
                                markPrice = mark[i + 1].Open;
                                SettleFunding(close, markPrice);
                            }
                            ApplySignalAdd(close, addMarket);
                        }
                    }
                }
            }

            var cancelled = !fullCandle && pending is not null && profitSignal;
            if (cancelled)
            {
                signalCancellations.Add(new(close, pending!.SignalMs));
                pending = null;
            }

            if (signalIndex < signals.Length && close == signals[signalIndex])
            {
                signalIndex++;
                var restingStop = exitReason == "STOP" && !options.StopClose;
                var marketReentry = !limitEntry && (fixedTake && exitReason == "TP" || side == 1 && restingStop);
                var shortLimitReentry = limitEntry && side == -1 && grid.Mode == "CUSTOM" && restingStop;
                var entryAfterExit = fullCandle && options.NextOpen && hasNextOpen && (marketReentry || shortLimitReentry);
                if (position is not null || pending is not null)
                {
                    missed++;
                    outcomes.Add(new(close, position is not null ? "position_open" : "limit_entry_pending"));
                }
                else if ((exitReason is not null || cancelled) && !grid.AllowEntryOnExitBar && !entryAfterExit)
                {
                    missed++;
                    blocked++;
                    outcomes.Add(new(close, "same_bar_reentry_blocked"));
                }
                else if (options.NextOpen && !hasNextOpen)
                {
                    outcomes.Add(new(close, "next_open_outside_window"));
                    deferrals.Add(new(close, "entry"));
                }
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
            AmbiguousLimitEntries = ambiguous, RejectedOrders = rejections, DeferredActions = deferrals,
            SignalExitCancellations = signalCancellations, RejectedAdds = addRejections,
            BlockedTakeSignals = blockedTakes, StopsAfterBlockedTake = stopsAfterBlockedTake, SignalStopExits = signalStopExits,
        };
    }

    private static double MarkedNet(Position position, double markPrice, double takerFee, int side)
    {
        var markValue = position.Quantity * markPrice;
        return side * (markValue - position.Cost) - position.EntryFee + position.Funding - markValue * takerFee;
    }
}
