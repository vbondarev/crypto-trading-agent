using System.Text.Json;
using Simulator.Core.Replay;
using Simulator.Core.Tests.Fixtures;

namespace Simulator.Core.Tests.Replay;

internal sealed record GridExpectation(SeriesResult Series, GridEvent[] Events)
{
    internal static GridExpectation Read(string path) =>
        JsonSerializer.Deserialize<GridExpectation>(File.ReadAllBytes(path), S01Fixture.Json)!;
}

internal static class GridComparison
{
    internal static void Verify(GridExpectation expected, SeriesResult actual, IReadOnlyList<GridEvent> events,
        InstrumentRules instrument, ReplayOptions options, bool withSignalActions = false)
    {
        ThrowFirst(
            Capture(() => VerifyEvents(expected.Events, events, instrument, options)),
            Capture(() => ReplayComparison.Verify(expected.Series, actual, instrument, withFundingAndBudget: true)),
            Capture(() => VerifyGridFields(expected.Series, actual, instrument, options)),
            withSignalActions ? Capture(() => VerifyActionFields(expected.Series, actual, instrument)) : null);
    }

    private static void VerifyEvents(GridEvent[] expected, IReadOnlyList<GridEvent> events, InstrumentRules instrument,
        ReplayOptions options)
    {
        var pullUpStep = PullUpStep(instrument, options);
        for (var i = 0; i < Math.Max(expected.Length, events.Count); i++)
        {
            var left = i < expected.Length ? expected[i] : null;
            var right = i < events.Count ? events[i] : null;
            var time = Math.Min(left?.TimeMs ?? long.MaxValue, right?.TimeMs ?? long.MaxValue);
            var label = new Site(time, $" событие {i + 1}");
            Check(label, "тип", left?.Kind, right?.Kind);
            Check(label, "время", left!.TimeMs, right!.TimeMs);
            Check(label, "сигнал", left.SignalMs, right.SignalMs);
            Check(label, "начало свечи", left.BarStartMs, right.BarStartMs);
            Check(label, "номер ордера", left.Order, right.Order);
            Check(label, "решение", left.Decision, right.Decision);
            Check(label, "отказ", left.Rejected, right.Rejected);
            Check(label, "неоднозначность", left.Ambiguous, right.Ambiguous);
            Check(label, "касание стопа", left.StopHit, right.StopHit);
            if (left.Kind == "trade_tick_order")
            {
                Steps(label, "цена стопа", left.Reference, right.Reference, (double)instrument.PriceTick);
            }
            else
            {
                Approx(label, "опорная цена", left.Reference, right.Reference);
            }

            Approx(label, "цена до округления", left.RawPrice, right.RawPrice);
            Steps(label, "порог подтяжки", left.PullUpPrice, right.PullUpPrice, pullUpStep);
            Approx(label, "funding", left.FundingPayment, right.FundingPayment);
            Approx(label, "комиссия", left.Fee, right.Fee);
            Steps(label, "количество", left.Quantity, right.Quantity, instrument.QuantityStep);
            if (left.Kind is "placed" or "take" or "stop_level" or "break_even_armed" or "trade_tick_order" || left is { Kind: "fill", Decision: "limit" or "add" }
                || left is { Kind: "plan", Price: not null } && left.Price != left.RawPrice)
            {
                Steps(label, "цена по шагам", left.Price, right.Price, (double)instrument.PriceTick);
            }
            else
            {
                Approx(label, "цена", left.Price, right.Price);
            }

            VerifyLeg(label, left.Leg, right.Leg, instrument);
        }

    }

    internal static void VerifyResult(SeriesResult series, SeriesResult actual, InstrumentRules instrument, ReplayOptions options,
        bool withSignalActions = false) =>
        ThrowFirst(Capture(() => ReplayComparison.Verify(series, actual, instrument, withFundingAndBudget: true)),
            Capture(() => VerifyGridFields(series, actual, instrument, options)),
            withSignalActions ? Capture(() => VerifyActionFields(series, actual, instrument)) : null);

    private static void VerifyGridFields(SeriesResult series, SeriesResult actual, InstrumentRules instrument, ReplayOptions options)
    {
        for (var i = 0; i < Math.Min(series.Minutes.Count, actual.Minutes.Count); i++)
        {
            if (series.Minutes[i].TimeMs != actual.Minutes[i].TimeMs)
            {
                break;
            }

            var time = new Site(series.Minutes[i].TimeMs);
            Check(time, "исполнено уровней", series.Minutes[i].FilledOrders, actual.Minutes[i].FilledOrders);
            Check(time, "активных уровней", series.Minutes[i].ActiveOrders, actual.Minutes[i].ActiveOrders);
        }

        var end = new Site(series.Minutes[^1].TimeMs);
        if (series.Position is { } leftPosition && actual.Position is { } rightPosition)
        {
            Check(end, "исполнено уровней в открытой позиции", leftPosition.FilledOrders, rightPosition.FilledOrders);
            Check(end, "активно уровней в открытой позиции", leftPosition.ActiveOrders, rightPosition.ActiveOrders);
            Steps(end, "следующий лимит", leftPosition.NextOrderPrice, rightPosition.NextOrderPrice, (double)instrument.PriceTick);
        }
        if (options.PartialExit is not null)
        {
            Check(end, "частичные исполнения", series.PartialTakeFills, actual.PartialTakeFills);
            Check(end, "отклонённые уровни тейка", series.RejectedTakeLevels, actual.RejectedTakeLevels);
            Check(end, "выходы по безубытку", series.BreakEvenExits, actual.BreakEvenExits);
            for (var i = 0; i < Math.Min(series.Trades.Count, actual.Trades.Count); i++)
            {
                CompareRecords(series.Trades[i].ExitLegs, actual.Trades[i].ExitLegs, leg => leg.TimeMs,
                    (site, a, b) => VerifyLeg(site, a, b, instrument));
            }

            if (series.Position is { } a && actual.Position is { } b)
            {
                Approx(end, "стоимость остатка", a.RemainingCost, b.RemainingCost);
                Approx(end, "реализовано по открытому остатку", a.RealizedPartialNet, b.RealizedPartialNet);
                Steps(end, "уровень безубытка", a.BreakEvenPrice, b.BreakEvenPrice, (double)instrument.PriceTick);
                Check(end, "отмена доборов", a.AveragingCancelled, b.AveragingCancelled);
                CompareRecords(a.ExitLegs, b.ExitLegs, leg => leg.TimeMs,
                    (site, left, right) => VerifyLeg(site, left, right, instrument));
            }
        }
        Check<string?>(end, "ожидающий лимит", series.Pending is null ? null : "pending", actual.Pending is null ? null : "pending");
        if (series.Pending is { } waiting)
        {
            var other = actual.Pending!;
            Check(end, "время ожидающего сигнала", waiting.SignalMs, other.SignalMs);
            Approx(end, "опорная цена ожидающего лимита", waiting.Reference, other.Reference);
            Steps(end, "цена ожидающего лимита", waiting.LimitPrice, other.LimitPrice, (double)instrument.PriceTick);
            Steps(end, "количество ожидающего лимита", waiting.Quantity, other.Quantity, instrument.QuantityStep);
            Steps(end, "порог ожидающего лимита", waiting.PullUpPrice, other.PullUpPrice, PullUpStep(instrument, options));
        }
        Check(end, "отмены подтяжкой", series.PullUpCancellations, actual.PullUpCancellations);
        Check(end, "неоднозначные касания", series.AmbiguousLimitEntries, actual.AmbiguousLimitEntries);
        Check(end, "число отклонённых ордеров", series.RejectedOrders.Count, actual.RejectedOrders.Count);
        for (var i = 0; i < series.RejectedOrders.Count; i++)
        {
            var left = series.RejectedOrders[i];
            var right = actual.RejectedOrders[i];
            var time = new Site(Math.Min(left.TimeMs, right.TimeMs));
            Check(time, "время отказа", left.TimeMs, right.TimeMs);
            Check(time, "номер отклонённого ордера", left.Order, right.Order);
            Steps(time, "количество отклонённого ордера", left.Quantity, right.Quantity, instrument.QuantityStep);
        }
    }

    private static void VerifyLeg(Site site, ExitLeg? expected, ExitLeg? actual, InstrumentRules instrument)
    {
        Check(site, "наличие ноги выхода", expected is not null, actual is not null);
        if (expected is null || actual is null)
        {
            return;
        }

        Check(site, "время ноги", expected.TimeMs, actual.TimeMs);
        Check(site, "причина ноги", expected.Reason, actual.Reason);
        if (expected.Reason == "TP")
        {
            Steps(site, "цена ноги", expected.Price, actual.Price, (double)instrument.PriceTick);
        }
        else
        {
            Approx(site, "цена ноги", expected.Price, actual.Price);
        }

        Steps(site, "количество ноги", expected.Quantity, actual.Quantity, instrument.QuantityStep);
        Approx(site, "стоимость входа ноги", expected.Cost, actual.Cost);
        Approx(site, "ценовой PnL ноги", expected.PricePnl, actual.PricePnl);
        Approx(site, "комиссия входа ноги", expected.EntryFee, actual.EntryFee);
        Approx(site, "комиссия выхода ноги", expected.ExitFee, actual.ExitFee);
        Approx(site, "funding ноги", expected.Funding, actual.Funding);
        Approx(site, "результат ноги", expected.Net, actual.Net);
    }

    private static void VerifyActionFields(SeriesResult expected, SeriesResult actual, InstrumentRules instrument)
    {
        ThrowFirst(
            Capture(() => CompareRecords(expected.DeferredActions, actual.DeferredActions,
                x => x.TimeMs, (t, a, b) => Check(t, "отложенное действие", a, b))),
            Capture(() => CompareRecords(expected.SignalExitCancellations, actual.SignalExitCancellations,
                x => x.TimeMs, (t, a, b) => Check(t, "отмена по сигнальному тейку", a, b))),
            Capture(() => CompareRecords(expected.RejectedAdds, actual.RejectedAdds, x => x.TimeMs, (t, a, b) =>
            {
                Check(t, "индекс отклонённого добора", a.Order, b.Order);
                Check(t, "минимум количества", a.QuantityBelowMinimum, b.QuantityBelowMinimum);
                Check(t, "минимум номинала", a.NotionalBelowMinimum, b.NotionalBelowMinimum);
                Steps(t, "цена порога добора", a.Threshold, b.Threshold, (double)instrument.PriceTick);
                Steps(t, "количество отклонённого добора", a.Quantity, b.Quantity, instrument.QuantityStep);
                Approx(t, "цена отклонённого добора", a.Price, b.Price);
                Approx(t, "номинал отклонённого добора", a.Notional, b.Notional);
            })));
        var end = new Site(expected.Minutes[^1].TimeMs);
        Check(end, "заблокированные тейки", expected.BlockedTakeSignals, actual.BlockedTakeSignals);
        Check(end, "стопы после блокировки тейка", expected.StopsAfterBlockedTake, actual.StopsAfterBlockedTake);
        Check(end, "сигнальные стопы", expected.SignalStopExits, actual.SignalStopExits);
    }

    private static void CompareRecords<T>(IReadOnlyList<T> expected, IReadOnlyList<T> actual, Func<T, long> time,
        Action<Site, T, T> compare) where T : class
    {
        for (var i = 0; i < Math.Max(expected.Count, actual.Count); i++)
        {
            var a = i < expected.Count ? expected[i] : null;
            var b = i < actual.Count ? actual[i] : null;
            var site = new Site(Math.Min(a is null ? long.MaxValue : time(a), b is null ? long.MaxValue : time(b)));
            if (a is null || b is null)
            {
                throw Mismatch(site, "наличие события", a, b);
            }

            Check(site, "метка события", time(a), time(b));
            compare(site, a, b);
        }
    }

    private static double PullUpStep(InstrumentRules instrument, ReplayOptions options) =>
        options is { Side: "SHORT", Calculation: "Full Candle", FirstOrderOffset: > 0, Grid.Mode: "CUSTOM" }
        && instrument.PriceScale is { } scale ? Math.Pow(10, -scale) : (double)instrument.PriceTick;

    private static ReplayComparison.Mismatch? Capture(Action compare)
    {
        try
        {
            compare();
            return null;
        }
        catch (ReplayComparison.Mismatch error) { return error; }
    }

    private static void ThrowFirst(params ReplayComparison.Mismatch?[] errors)
    {
        ReplayComparison.Mismatch? first = null;
        foreach (var error in errors)
        {
            if (error is not null && (first is null || error.Time < first.Time))
            {
                first = error;
            }
        }

        if (first is not null)
        {
            throw first;
        }
    }

    private readonly record struct Site(long Time, string Label = "");

    private static void Steps(Site time, string field, double? left, double? right, double step)
    {
        if (left is null || right is null)
        {
            Check(time, field, left, right);
            return;
        }
        var a = left.Value / step;
        var b = right.Value / step;
        if (Math.Abs(a - Math.Round(a)) > 1e-8 || Math.Abs(b - Math.Round(b)) > 1e-8
            || Math.Round(a) != Math.Round(b) || !double.IsFinite(a) || !double.IsFinite(b))
        {
            throw Mismatch(time, field, left, right);
        }
    }

    private static void Approx(Site time, string field, double? left, double? right)
    {
        if (left is null || right is null)
        {
            Check(time, field, left, right);
        }
        else if (!(Math.Abs(left.Value - right.Value) <= S01Fixture.MoneyTolerance))
        {
            throw Mismatch(time, field, left, right);
        }
    }

    private static void Check<T>(Site time, string field, T left, T right)
    {
        if (!EqualityComparer<T>.Default.Equals(left, right))
        {
            throw Mismatch(time, field, left, right);
        }
    }

    private static ReplayComparison.Mismatch Mismatch<T>(Site site, string field, T left, T right) =>
        new(site.Time, FormattableString.Invariant(
            $"{DateTimeOffset.FromUnixTimeMilliseconds(site.Time):O}{site.Label} | {field} | Эталон: {(object?)left ?? "нет"} | C#: {(object?)right ?? "нет"}"));
}
