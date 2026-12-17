using Simulator.Core.History;
using Simulator.Core.Veles;

namespace Simulator.Core.Replay;

public static class ReplayEngine
{
    private readonly record struct Position(ReplayGrid Plan, long EntryMs, long FundingSince, double Cost,
        double Quantity, double EntryFee, int Filled, int ActiveEnd, double LastFill,
        double Funding = 0, bool TakeSignalBlocked = false, List<ExitLeg>? Legs = null,
        double PartialNet = 0, double? BreakEven = null)
    {
        internal double Average => Cost / Quantity;
        internal int CompletedTakes => Legs?.Count ?? 0;
    }

    public static ReplayResult Run(PreparedReplay input)
    {
        if (input.Signals.Length != 1)
        {
            throw new ArgumentException("Для серии сигналов используйте RunSeries.", nameof(input));
        }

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
            SignalStopExits = series.SignalStopExits, PartialTakeFills = series.PartialTakeFills,
            RejectedTakeLevels = series.RejectedTakeLevels, BreakEvenExits = series.BreakEvenExits,
        };
    }

    public static SeriesResult RunSeries(PreparedReplay input) => RunSeries(input, null);

    public static SeriesResult RunSeries(PreparedReplay input, Action<GridEvent>? observe) => RunSeries(input, observe, null, null);

    internal static SeriesResult RunObserved(PreparedReplay input, Action<GridEvent> observe, Action<MinuteState> onMinute) =>
        RunSeries(input, observe, null, onMinute);

    public static ReplayReport RunReport(PreparedReplay input, ReplayReportOptions? options = null,
        Action<MinuteState>? onMinute = null)
        => RunReport(input, options ?? new(), onMinute, values: null);

    public static ReplayReport RunReport(PreparedReplay input, ReplayReportOptions? options,
        Action<MinuteState>? onMinute, Action<GridEvent>? observe)
        => RunReport(input, options ?? new(), onMinute, null, observe: observe);

    internal static ReplayReport RunResearch(PreparedReplay input, ReplayTradeValues values) =>
        RunReport(input, new(), null, values);

    internal static ReplayReport RunReportWithClosedMpu(PreparedReplay input, ReplayReportOptions options,
        Action<MinuteCloseMpuBasis> observeClosedMinuteMpu) =>
        RunReport(input, options with { TrackReferenceMpu = true }, null, null, observeClosedMinuteMpu);

    internal static SeriesResult RunReference(PreparedReplay input, ReplayTradeValues values) =>
        RunSeries(input, null, null, null, values);

    private static ReplayReport RunReport(PreparedReplay input, ReplayReportOptions options, Action<MinuteState>? onMinute,
        ReplayTradeValues? values, Action<MinuteCloseMpuBasis>? observeClosedMinuteMpu = null,
        Action<GridEvent>? observe = null)
    {
        var side = input.Options.Side == "LONG" ? 1 : -1;
        var statistics = new ReplayStatisticsCollector(input.Instrument, input.Options.Slippage, side, options.TrackReferenceMpu,
            observeClosedMinuteMpu);
        if (input.Options.Calculation != "Tick Data")
        {
            return statistics.Complete(input, RunSeries(input, observe, statistics, onMinute, values), options);
        }

        var trace = new List<GridEvent>();
        void Capture(GridEvent value)
        {
            if (value.TradeTickTimeSeconds is not null)
            {
                trace.Add(value);
            }

            observe?.Invoke(value);
        }

        var report = statistics.Complete(input, RunSeries(input, Capture, statistics, onMinute, values), options);
        var velesOpenMpu = VelesTickOpenMpu.Calculate(input, report.Replay.Position, trace);
        return report with
        {
            TickTrace = trace.AsReadOnly(),
            Statistics = report.Statistics with { VelesOpenMpu = velesOpenMpu },
        };
    }

    private static SeriesResult RunSeries(PreparedReplay input, Action<GridEvent>? observe,
        ReplayStatisticsCollector? statistics, Action<MinuteState>? onMinute, ReplayTradeValues? research = null)
    {
        var trade = input.Trade;
        var mark = input.Mark;
        var instrument = input.Instrument;
        var options = input.Options;
        var grid = input.Grid;
        var side = options.Side == "LONG" ? 1 : -1;
        var fullCandle = options.Calculation == "Full Candle";
        var tickData = options.Calculation == "Tick Data";
        if (tickData)
        {
            foreach (var candle in trade)
            {
                if (input.TradeTicksAt(candle.StartMs) is null)
                {
                    throw new InvalidDataException($"Tick Data: отсутствуют сделки для обязательной минуты {candle.StartMs}.");
                }
            }
        }

        var limitEntry = options.FirstOrderOffset > 0;
        var signalGrid = grid.Mode == GridCode.Signal;
        var fixedTake = options.Exit == "fixed";
        var partial = input.Partial;
        var hasTake = fixedTake || partial is not null;
        var useTradeTicks = fullCandle && side == 1 && fixedTake && !options.StopClose && options.SignalStop is null;
        var shortFullPartial = fullCandle && side == -1 && partial is not null;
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
        var partialFills = 0;
        var breakEvenExits = 0;
        var takeRejections = new HashSet<(long Entry, int Level, int Filled)>();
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

        void Open(ReplayGrid plan, long stamp, long barStart, bool limit, decimal? tickTime = null)
        {
            var order = plan.Orders[0];
            var cost = order.Price * order.Quantity;
            var fee = cost * (limit ? options.MakerFee : options.TakerFee);
            var activeEnd = limit ? signalGrid ? 1 : Activate(0, plan.Orders.Length) : Activate(1, plan.Orders.Length);
            position = new(plan, stamp, limit ? barStart : stamp, cost, order.Quantity, fee, 1, activeEnd, order.Price);
            fees += fee;
            statistics?.OnOpen(order.Price, order.Quantity, limit ? null : plan.Reference);
            research?.OnOpen(plan.SignalMs);
            observe?.Invoke(new("fill", stamp, 0, Price: order.Price, Quantity: order.Quantity, Fee: fee,
                Reference: tickTime is not null ? plan.Reference : null,
                Decision: limit ? "limit" : "market", SignalMs: plan.SignalMs, BarStartMs: barStart)
            {
                TradeTickTimeSeconds = tickTime
            });
        }

        bool Place(long stamp, double reference, decimal? tickTime = null)
        {
            var plan = ReplayGrid.Plan(stamp, reference, budget, side, fullCandle, options, grid, instrument);
            var rejected = false;
            for (var k = 0; k < plan.Orders.Length; k++)
            {
                var order = plan.Orders[k];
                observe?.Invoke(new("plan", stamp, k, order.RawPrice, order.Price, order.Quantity,
                    Reference: reference, Rejected: order.Rejected));
                if (!order.Rejected)
                {
                    continue;
                }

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

            var fillStamp = tickTime is { } seconds ? TickMilliseconds(seconds) : stamp;
            Open(plan, fillStamp, options.NextOpen ? stamp : stamp - PreparedReplay.MinuteMs, limit: false, tickTime);
            outcomes.Add(new(stamp, "opened"));
            return true;
        }

        double Target(Position active)
        {
            var offset = partial is null ? options.TakeProfit : partial.Takes[active.CompletedTakes].Offset;
            return ReplayGrid.RoundPrice(active.Average * (1 + side * offset), instrument.PriceTick,
                up: partial is not null && side == -1 && !fullCandle);
        }

        double? TakeQuantity(Position active, long stamp, long barStart)
        {
            if (partial is null)
            {
                return active.Quantity;
            }

            const double tolerance = 1e-12;
            var index = active.CompletedTakes;
            var quantity = index == partial.Takes.Length - 1 ? active.Quantity
                : ReplayGrid.Step(active.Quantity * partial.Takes[index].Share / input.RemainingShares[index],
                    instrument.QuantityStep, up: false);
            if (quantity > 0 && quantity >= instrument.MinimumQuantity - tolerance
                && (quantity >= active.Quantity || active.Quantity - quantity >= instrument.MinimumQuantity - tolerance))
            {
                return quantity;
            }

            takeRejections.Add((active.EntryMs, index, active.Filled));
            observe?.Invoke(new("take_rejected", stamp, Order: index, Quantity: quantity,
                SignalMs: active.Plan.SignalMs, BarStartMs: barStart));
            return null;
        }

        double? StopLevel(Position active)
        {
            if (options.Stop is not { } stop || active.Filled != active.Plan.Orders.Length)
            {
                return null;
            }

            var raw = lastFillStop ? active.LastFill * (1 - side * stop)
                : active.Plan.Orders[0].Price * (1 - side * (grid.Offsets[^1] + stop));
            return ReplayGrid.RoundPrice(raw, instrument.PriceTick);
        }

        bool RestingStopAtOpen(Position active, double price) =>
            (!options.StopClose && StopLevel(active) is { } stop && side * (price - stop) <= 0)
            || (active.BreakEven is { } protection && side * (price - protection) <= 0);

        void RecordPeak(double markPrice)
        {
            if (statistics is not null && position is { } active)
            {
                statistics.OnPeak(realized + MarkedNet(active, markPrice, options.TakerFee, side));
            }
        }

        void RecordRisk(double tradePrice, double markPrice)
        {
            if (statistics is not null && position is { } active)
            {
                statistics.OnRisk(side * (active.Quantity * tradePrice - active.Cost),
                    MarkedNet(active, markPrice, options.TakerFee, side), active.PartialNet, realized, active.Cost);
            }
        }

        void ObserveNextOpen(long stamp, double closingMark, double openingTrade, double openingMark)
        {
            RecordPeak(closingMark);
            SettleFunding(stamp, openingMark);
            RecordPeak(openingMark);
            RecordRisk(openingTrade, openingMark);
        }

        void RecordMinuteClose(Position active, double price, bool shortBreakEven = false) =>
            statistics?.OnMinuteClose(price, side * (active.Quantity * price - active.Cost), shortBreakEven);

        void SettleFunding(long stamp, double markOpen)
        {
            if (position is not { } held || held.FundingSince >= stamp || lastFunding == stamp
                || !input.TryFunding(stamp, out var rate))
            {
                return;
            }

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
            {
                return false;
            }

            var order = active.Plan.Orders[active.Filled];
            var price = reference * (1 + side * options.Slippage);
            var quantity = price > 0 ? ReplayGrid.Step(order.Allocation / price, instrument.QuantityStep, up: false) : 0;
            var notional = price * quantity;
            var quantityFailed = quantity < instrument.MinimumQuantity;
            var notionalFailed = notional < instrument.MinimumNotional || price <= 0 || !double.IsFinite(notional);
            if (quantityFailed || notionalFailed)
            {
                addRejections.Add(new(stamp, active.Filled, order.Price, price, quantity, notional, quantityFailed, notionalFailed));
                if (statistics is not null)
                {
                    statistics.OnRejectedAdd(StopLevel(active), active.BreakEven);
                }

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
            statistics?.OnFill(price, quantity, reference);
            statistics?.OnCost(active.Cost + notional);
            observe?.Invoke(new("fill", stamp, active.Filled, Price: price, Quantity: quantity, Fee: fee,
                Decision: "signal_add", SignalMs: active.Plan.SignalMs,
                BarStartMs: options.NextOpen ? stamp : stamp - PreparedReplay.MinuteMs));
            return true;
        }

        void Exit(Position active, double target, long close, long barStart, string phase, string reason = ExitCode.Tp,
            double? takeQuantity = null, decimal? tickTime = null, double? tickPrice = null)
        {
            var quantity = takeQuantity ?? active.Quantity;
            var fraction = quantity / active.Quantity;
            var cost = active.Cost * fraction;
            var entryFee = active.EntryFee * fraction;
            var exitFunding = active.Funding * fraction;
            var exitFee = quantity * target * (reason == ExitCode.Tp ? options.MakerFee : options.TakerFee);
            var pricePnl = side * (quantity * target - cost);
            var totalFee = entryFee + exitFee;
            var netBeforeFunding = pricePnl - totalFee;
            var net = netBeforeFunding + exitFunding;
            realized += net;
            fees += exitFee;
            var leg = partial is null ? null : new ExitLeg(close, reason, target, quantity,
                cost, pricePnl, entryFee, exitFee, exitFunding, net) { TradeTickTimeSeconds = tickTime };
            observe?.Invoke(new(reason == ExitCode.Tp ? "take" : "exit", close, Price: target, Quantity: quantity, Fee: exitFee,
                Reference: tickPrice, Decision: reason == ExitCode.Tp ? phase : reason, SignalMs: active.Plan.SignalMs,
                BarStartMs: options.NextOpen && reason is ExitCode.Signal or ExitCode.SignalStop ? close : barStart) { Leg = leg, TradeTickTimeSeconds = tickTime });

            if (quantity < active.Quantity)
            {
                statistics?.OnPartial(target, quantity, pricePnl);
                partialFills++;
                var legs = active.Legs ?? [];
                var remaining = active with
                {
                    Quantity = active.Quantity - quantity, Cost = active.Cost - cost,
                    EntryFee = active.EntryFee - entryFee, Funding = active.Funding - exitFunding,
                    PartialNet = active.PartialNet + net, Legs = legs,
                };
                if (partial!.BreakEven is { } protection)
                {
                    var basis = protection.Basis == "take_profit" && legs.Count > 0 ? legs[^1].Price : active.Average;
                    var level = ReplayGrid.RoundPrice(basis * (1 + side * protection.Offset), instrument.PriceTick,
                        up: side == -1 && !fullCandle);
                    remaining = remaining with { BreakEven = level, ActiveEnd = active.Filled };
                    observe?.Invoke(new("break_even_armed", close, Price: level, SignalMs: active.Plan.SignalMs,
                        BarStartMs: barStart));
                }
                legs.Add(leg!);
                position = remaining;
                return;
            }

            var prior = active.Legs;
            if (prior is not null)
            {
                var priorQuantity = new CompensatedSum();
                var priorCost = new CompensatedSum();
                var priorPnl = new CompensatedSum();
                var priorEntryFee = new CompensatedSum();
                var priorExitFee = new CompensatedSum();
                var priorTotalFee = new CompensatedSum();
                var priorFunding = new CompensatedSum();
                foreach (var earlier in prior)
                {
                    priorQuantity.Add(earlier.Quantity);
                    priorCost.Add(earlier.Cost);
                    priorPnl.Add(earlier.PricePnl);
                    priorEntryFee.Add(earlier.EntryFee);
                    priorExitFee.Add(earlier.ExitFee);
                    priorTotalFee.Add(earlier.EntryFee + earlier.ExitFee);
                    priorFunding.Add(earlier.Funding);
                }

                totalFee += priorTotalFee.Value;
                quantity += priorQuantity.Value;
                cost += priorCost.Value;
                pricePnl += priorPnl.Value;
                entryFee += priorEntryFee.Value;
                exitFee += priorExitFee.Value;
                exitFunding += priorFunding.Value;
                net += active.PartialNet;
                netBeforeFunding = pricePnl - totalFee;
            }
            trades.Add(new(active.EntryMs, close, options.Side, reason, active.Filled,
                cost / quantity, target, quantity, pricePnl, entryFee, exitFee, net)
            {
                Funding = exitFunding,
                ExitLegs = leg is null ? [] : prior is null ? [leg] : [.. prior, leg],
            });
            statistics?.OnClose(cost, totalFee);
            research?.OnClose(close, net);
            budget += Math.Max(0, netBeforeFunding) * options.Reinvest;
            position = null;
            if (reason == ExitCode.SignalStop)
            {
                signalStopExits++;
            }

            if (reason == ExitCode.BreakEven)
            {
                breakEvenExits++;
            }

            if ((reason is ExitCode.Stop or ExitCode.SignalStop or ExitCode.BreakEven) && active.TakeSignalBlocked)
            {
                stopsAfterBlockedTake++;
            }
        }

        static long TickMilliseconds(decimal seconds) => (long)(seconds * 1000);

        (decimal Price, double Quantity)? activeTickTake = null;
        var tickExitInPreviousMinute = false;

        decimal TickLevel(double price) => decimal.Round((decimal)price, instrument.PriceTick.Scale);

        void RefreshTickTake(TradeTick tick, long barStart)
        {
            activeTickTake = null;
            if (position is not { } held || TakeQuantity(held, TickMilliseconds(tick.TimeSeconds), barStart) is not { } quantity)
            {
                return;
            }

            var target = Target(held);
            activeTickTake = (TickLevel(target), quantity);
            observe?.Invoke(new("take_activated", TickMilliseconds(tick.TimeSeconds), held.CompletedTakes,
                Price: target, Quantity: quantity, SignalMs: held.Plan.SignalMs, BarStartMs: barStart)
            {
                TradeTickTimeSeconds = tick.TimeSeconds
            });
        }

        void RunTickMinute(Candle candle, Candle marking, bool enter)
        {
            SettleFunding(candle.StartMs, marking.Open);
            var ticks = input.TradeTicksAt(candle.StartMs)!.Trades;
            if (enter && Place(candle.StartMs, (double)ticks[0].Price, ticks[0].TimeSeconds))
            {
                RefreshTickTake(ticks[0], candle.StartMs);
                ticks = ticks[1..];
            }

            if (position is not null)
            {
                statistics?.OnOccupied();
            }

            tickExitInPreviousMinute = false;
            foreach (var tick in ticks)
            {
                if (position is not { } held)
                {
                    break;
                }

                var stamp = TickMilliseconds(tick.TimeSeconds);
                var afterAdds = held;
                // Only orders already active at the beginning of this record may fill on this print.
                while (afterAdds.Filled < held.ActiveEnd && tick.Price <= TickLevel(held.Plan.Orders[afterAdds.Filled].Price))
                {
                    var order = held.Plan.Orders[afterAdds.Filled];
                    var cost = order.Price * order.Quantity;
                    var fee = cost * options.MakerFee;
                    fees += fee;
                    statistics?.OnFill(order.Price, order.Quantity, null);
                    observe?.Invoke(new("fill", stamp, afterAdds.Filled, Price: order.Price, Quantity: order.Quantity,
                        Fee: fee, Reference: (double)tick.Price, Decision: "add", SignalMs: held.Plan.SignalMs, BarStartMs: candle.StartMs)
                    {
                        TradeTickTimeSeconds = tick.TimeSeconds
                    });
                    afterAdds = afterAdds with
                    {
                        Cost = afterAdds.Cost + cost, Quantity = afterAdds.Quantity + order.Quantity,
                        EntryFee = afterAdds.EntryFee + fee, Filled = afterAdds.Filled + 1, LastFill = order.Price,
                    };
                }

                if (afterAdds.Filled != held.Filled)
                {
                    position = afterAdds with { ActiveEnd = Activate(afterAdds.Filled, held.Plan.Orders.Length) };
                    RefreshTickTake(tick, candle.StartMs);
                }
                else if (activeTickTake is { } take && tick.Price >= take.Price)
                {
                    Exit(held, (double)take.Price, stamp, candle.StartMs, "tick", takeQuantity: take.Quantity,
                        tickTime: tick.TimeSeconds, tickPrice: (double)tick.Price);
                    tickExitInPreviousMinute = position is null;
                    RefreshTickTake(tick, candle.StartMs);
                }
            }

            if (position is { } left)
            {
                RecordMinuteClose(left, candle.Close);
            }

            RecordRisk(candle.Close, marking.Close);
        }

        void FinishMinute(Candle candle, int i, double markPrice, bool isLast)
        {
            var close = candle.StartMs + PreparedReplay.MinuteMs;
            openNet = position is { } current ? MarkedNet(current, markPrice, options.TakerFee, side) : 0;
            if (research is not null && position is { } studied)
            {
                var closePrice = candle.Close * (1 - side * options.Slippage);
                var closeNotional = studied.Quantity * closePrice;
                var net = side * (closeNotional - studied.Cost) - studied.EntryFee + studied.Funding
                    - closeNotional * options.TakerFee + studied.PartialNet;
                research.OnMinute(close, net);
            }

            statistics?.OnEquity(realized + openNet);
            if (close % 86_400_000 == 0 || isLast)
            {
                statistics?.OnCurve(close, realized, openNet, budget);
            }

            minutes[i] = new MinuteState(close, realized + openNet, realized, side * position?.Quantity ?? 0, markPrice)
            {
                Funding = funding, Budget = budget, FilledOrders = position?.Filled ?? 0,
                ActiveOrders = position is { } p ? p.ActiveEnd - p.Filled : 0,
            };
            onMinute?.Invoke(minutes[i]);
        }

        if (!tickData && !signals.IsEmpty && signals[0] == trade[0].StartMs)
        {
            signalIndex++;
            if (fullCandle && options.NextOpen && !limitEntry)
            {
                statistics?.OnEntrySignal();
                if (Place(signals[0], trade[0].Open) && statistics is not null)
                {
                    RecordPeak(mark[0].Open);
                    RecordRisk(trade[0].Open, mark[0].Open);
                }
            }
        }

        for (var i = 0; i < trade.Length; i++)
        {
            var candle = trade[i];
            var close = candle.StartMs + PreparedReplay.MinuteMs;
            var markPrice = mark[i].Close;
            if (tickData)
            {
                var enter = signalIndex < signals.Length && candle.StartMs == signals[signalIndex];
                if (enter)
                {
                    signalIndex++;
                    statistics?.OnEntrySignal();
                    if (position is not null || tickExitInPreviousMinute && !grid.AllowEntryOnExitBar)
                    {
                        missed++;
                        if (position is null)
                        {
                            blocked++;
                        }

                        outcomes.Add(new(candle.StartMs, position is null ? "same_bar_reentry_blocked" : "position_open"));
                        enter = false;
                    }
                }

                RunTickMinute(candle, mark[i], enter);
                if (i + 1 == trade.Length && signalIndex < signals.Length && signals[signalIndex] == close)
                {
                    statistics?.OnEntrySignal();
                    if (position is not null)
                    {
                        missed++;
                        outcomes.Add(new(close, "position_open"));
                    }
                    else
                    {
                        outcomes.Add(new(close, "next_open_outside_window"));
                        deferrals.Add(new(close, "entry"));
                    }
                }

                FinishMinute(candle, i, markPrice, i + 1 == trade.Length);
                continue;
            }

            var adverse = side == 1 ? candle.Low : candle.High;
            var favorable = side == 1 ? candle.High : candle.Low;
            string? exitReason = null;
            var filledLimit = false;
            var hasNextOpen = i + 1 < trade.Length;
            double? market = options.NextOpen ? hasNextOpen ? trade[i + 1].Open : null : candle.Close;
            var profitSignal = options.Exit == "signal" && input.HasExit(close);
            SettleFunding(candle.StartMs, mark[i].Open);
            if (statistics is not null)
            {
                RecordRisk(candle.Open, mark[i].Open);
            }

            if (pending is { } waiting)
            {
                var (decision, uncertain) = waiting.Check(candle, side, fullCandle, grid.LimitEntryPriority);
                if (uncertain)
                {
                    ambiguous++;
                }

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
                    if (statistics is not null && side * (candle.Open - waiting.Orders[0].Price) <= 0)
                    {
                        RecordPeak(mark[i].Open);
                        RecordRisk(candle.Open, mark[i].Open);
                    }
                }
            }

            var openingTake = false;
            double? openingBreakEven = null;
            if (position is not null)
            {
                statistics?.OnOccupied();
            }

            if (position is { } atOpen && !filledLimit && hasTake)
            {
                var target = Target(atOpen);
                var addHasPriority = fullCandle && !signalGrid && atOpen.Filled < atOpen.ActiveEnd
                    && side * (adverse - atOpen.Plan.Orders[atOpen.Filled].Price) <= 0;
                var stopAtOpen = RestingStopAtOpen(atOpen, candle.Open);
                if (side * (candle.Open - target) >= 0 && !addHasPriority && !stopAtOpen
                    && TakeQuantity(atOpen, close, candle.StartMs) is { } openingQuantity)
                {
                    openingTake = true;
                    openingBreakEven = atOpen.BreakEven;
                    if (fullCandle && fixedTake)
                    {
                        RecordMinuteClose(atOpen, candle.Close);
                    }

                    Exit(atOpen, target, close, candle.StartMs, "open", takeQuantity: openingQuantity);
                    exitReason = position is null ? ExitCode.Tp : null;
                    RecordPeak(mark[i].Open);
                }
            }
            if (statistics is not null && position is { } atPeak && !openingTake && !filledLimit
                && !RestingStopAtOpen(atPeak, candle.Open))
            {
                RecordPeak(mark[i].Open);
            }

            var adds = 0;
            if (openingAdd is { } queued)
            {
                openingAdd = null;
                if (ApplySignalAdd(queued.Time, queued.Price))
                {
                    adds = 1;
                }
            }
            if (position is { } active)
            {
                while (!signalGrid && active.Filled < active.ActiveEnd && !(grid.OneFill && (adds != 0 || filledLimit)))
                {
                    var order = active.Plan.Orders[active.Filled];
                    if (side * (adverse - order.Price) > 0)
                    {
                        break;
                    }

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
                    statistics?.OnFill(order.Price, order.Quantity, null);
                }

                if (adds != 0 || filledLimit)
                {
                    active = active with { ActiveEnd = Activate(active.Filled, active.Plan.Orders.Length) };
                }

                position = active;
                var breakEven = openingTake && !(fullCandle && active.CompletedTakes == 1)
                    ? openingBreakEven : active.BreakEven;
                var breakEvenHit = breakEven is { } be && side * (adverse - be) <= 0;
                var stop = StopLevel(active);
                var stopHit = stop is { } level && side * ((options.StopClose ? candle.Close : adverse) - level) <= 0;
                if (options.Stop is not null)
                {
                    observe?.Invoke(new("stop_level", close, Price: stop,
                        Decision: lastFillStop ? "last_fill_percent" : "anchor_additive", SignalMs: active.Plan.SignalMs,
                        BarStartMs: candle.StartMs) { StopHit = stopHit });
                }

                var ticksPreferTake = false;
                if (useTradeTicks && stopHit && active.EntryMs < candle.StartMs && !filledLimit && adds == 0
                    && stop < candle.Open && input.TradeTicksAt(candle.StartMs) is { } ticks)
                {
                    var take = Target(active);
                    if (candle.Open < take && take <= candle.High)
                    {
                        ticksPreferTake = ticks.TakePrecedesStop(take, stop!.Value);
                        observe?.Invoke(new("trade_tick_order", close, Price: take, Reference: stop,
                            Decision: ticksPreferTake ? "take_first" : "stop_priority", SignalMs: active.Plan.SignalMs,
                            BarStartMs: candle.StartMs));
                    }
                }

                const double thresholdTolerance = 1e-12;
                var move = side * (candle.Close / active.Average - 1);
                var signalStopHit = options.SignalStop is { } protection && input.HasStop(close)
                    && (protection.Offset is not { } offset || (offset < 0
                        ? move <= offset + thresholdTolerance
                        : move >= offset - thresholdTolerance));
                double? fill = null;
                var exitQuantity = active.Quantity;
                var exitDeferred = false;
                var exitFactor = 1 - side * options.Slippage;

                if (shortFullPartial && partial!.Takes.Length == 2 && active.CompletedTakes == 1
                    && !openingTake && !filledLimit && adds == 0 && breakEvenHit && candle.Open < breakEven!.Value
                    && !stopHit && !signalStopHit && favorable <= Target(active)
                    && TakeQuantity(active, close, candle.StartMs) is { } restingQuantity)
                {
                    fill = Target(active);
                    exitQuantity = restingQuantity;
                    exitReason = ExitCode.Tp;
                }
                else if (breakEvenHit && (!stopHit || side * (breakEven!.Value - stop!.Value) >= 0))
                {
                    var breakEvenFillLevel = breakEven!.Value;
                    fill = (side == 1 ? Math.Min(candle.Open, breakEvenFillLevel) : Math.Max(candle.Open, breakEvenFillLevel)) * exitFactor;
                    exitReason = ExitCode.BreakEven;
                }
                else if (stopHit && !ticksPreferTake)
                {
                    var raw = options.StopClose ? candle.Close : side == 1
                        ? Math.Min(candle.Open, stop!.Value) : Math.Max(candle.Open, stop!.Value);
                    fill = raw * exitFactor;
                    exitReason = ExitCode.Stop;
                }
                else if (signalStopHit && market is { } stopMarket)
                {
                    fill = stopMarket * exitFactor;
                    exitReason = ExitCode.SignalStop;
                }
                else if (hasTake)
                {
                    if ((!openingTake || shortFullPartial && active.CompletedTakes == 1 && !signalStopHit)
                        && adds == 0 && (fullCandle || !filledLimit))
                    {
                        var target = Target(active);
                        if (side * (favorable - target) >= 0
                            && TakeQuantity(active, close, candle.StartMs) is { } targetQuantity)
                        {
                            fill = target;
                            exitQuantity = targetQuantity;
                            exitReason = ExitCode.Tp;
                        }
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
                        exitReason = ExitCode.Signal;
                    }
                    else
                    {
                        deferrals.Add(new(close, "signal_take_profit"));
                        exitDeferred = true;
                    }
                }

                if (statistics is not null)
                {
                    var tradeRisk = adverse;
                    var markRisk = side == 1 ? mark[i].Low : mark[i].High;
                    if (fill is { } stopExecution && exitReason is ExitCode.Stop or ExitCode.BreakEven or ExitCode.SignalStop)
                    {
                        if (exitReason == ExitCode.SignalStop || (exitReason == ExitCode.Stop && options.StopClose))
                        {
                            tradeRisk = side == 1 ? Math.Min(adverse, stopExecution) : Math.Max(adverse, stopExecution);
                        }
                        else
                        {
                            tradeRisk = stopExecution;
                            var trigger = exitReason == ExitCode.BreakEven ? breakEven!.Value : stop!.Value;
                            markRisk = side * (candle.Open - trigger) <= 0 ? mark[i].Open : tradeRisk;
                        }
                    }
                    RecordRisk(tradeRisk, markRisk);
                    RecordMinuteClose(active, candle.Close, fullCandle && side == -1 && exitReason == ExitCode.BreakEven);
                }

                if (fill is { } execution)
                {
                    if (options.NextOpen && exitReason is ExitCode.Signal or ExitCode.SignalStop)
                    {
                        ObserveNextOpen(close, mark[i].Close, trade[i + 1].Open, mark[i + 1].Open);
                    }

                    Exit(position!.Value, execution, close, candle.StartMs, "range", exitReason!, exitQuantity);
                    if (fullCandle && exitReason == ExitCode.Tp && position is { CompletedTakes: 1 } remainder)
                    {
                        if (remainder.BreakEven is { } armed && side * (adverse - armed) <= 0)
                        {
                            var price = (side == 1 ? Math.Min(execution, armed) : Math.Max(execution, armed)) * exitFactor;
                            Exit(remainder, price, close, candle.StartMs, "range", ExitCode.BreakEven);
                            exitReason = ExitCode.BreakEven;
                        }
                        else if (shortFullPartial && !signalStopHit && favorable <= Target(remainder)
                            && TakeQuantity(remainder, close, candle.StartMs) is { } nextQuantity)
                        {
                            Exit(remainder, Target(remainder), close, candle.StartMs, "range", takeQuantity: nextQuantity);
                        }
                    }
                    if (position is not null)
                    {
                        exitReason = null;
                    }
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
                        {
                            deferrals.Add(new(close, "signal_add"));
                        }
                        else if (options.NextOpen && hasTake && side * (addMarket - Target(active)) >= 0)
                        {
                            openingAdd = (close, addMarket);
                        }
                        else
                        {
                            if (options.NextOpen)
                            {
                                markPrice = mark[i + 1].Open;
                                ObserveNextOpen(close, mark[i].Close, addMarket, markPrice);
                            }
                            if (ApplySignalAdd(close, addMarket))
                            {
                                RecordRisk(addMarket, markPrice);
                            }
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
                statistics?.OnEntrySignal();
                var restingStop = exitReason == ExitCode.Stop && !options.StopClose;
                var marketReentry = !limitEntry && (fixedTake && exitReason == ExitCode.Tp || side == 1 && restingStop);
                var shortLimitReentry = limitEntry && side == -1 && grid.Mode == GridCode.Custom && (restingStop || exitReason == ExitCode.BreakEven);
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
                else
                {
                    var entryMarket = options.NextOpen ? trade[i + 1].Open : candle.Close;
                    if (Place(close, entryMarket))
                    {
                        if (options.NextOpen)
                        {
                            markPrice = mark[i + 1].Open;
                        }

                        RecordRisk(entryMarket, markPrice);
                    }
                }
            }

            FinishMinute(candle, i, markPrice, i + 1 == trade.Length);
        }

        var open = position is { } left
            ? new OpenPosition(left.EntryMs, left.Average, left.Quantity, openNet)
            {
                EntryFee = left.EntryFee, Funding = left.Funding, FilledOrders = left.Filled,
                NextOrderPrice = left.Filled < left.Plan.Orders.Length ? left.Plan.Orders[left.Filled].Price : null,
                ActiveOrders = left.ActiveEnd - left.Filled,
                RemainingCost = partial is not null ? left.Cost : 0, RealizedPartialNet = left.PartialNet,
                BreakEvenPrice = left.BreakEven, AveragingCancelled = left.BreakEven is not null,
                ExitLegs = left.Legs is { } legs ? legs.ToArray() : [],
            }
            : null;
        return new SeriesResult(options.Side, trades, outcomes, open, fees, realized, realized + openNet, minutes, missed, blocked)
        {
            Funding = funding, FinalBudget = budget, Pending = pending?.Pending, PullUpCancellations = cancellations,
            AmbiguousLimitEntries = ambiguous, RejectedOrders = rejections, DeferredActions = deferrals,
            SignalExitCancellations = signalCancellations, RejectedAdds = addRejections,
            BlockedTakeSignals = blockedTakes, StopsAfterBlockedTake = stopsAfterBlockedTake, SignalStopExits = signalStopExits,
            PartialTakeFills = partialFills, RejectedTakeLevels = takeRejections.Count, BreakEvenExits = breakEvenExits,
        };
    }

    private static double MarkedNet(Position position, double markPrice, double takerFee, int side)
    {
        var markValue = position.Quantity * markPrice;
        return side * (markValue - position.Cost) - position.EntryFee + position.Funding - markValue * takerFee;
    }
}
