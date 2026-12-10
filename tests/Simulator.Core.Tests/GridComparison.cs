using System.Text.Json;
using Simulator.Core;
using Xunit;

namespace Simulator.Core.Tests;

internal sealed record GridExpectation(SeriesResult Series, GridEvent[] Events)
{
    internal static GridExpectation Read(string path) =>
        JsonSerializer.Deserialize<GridExpectation>(File.ReadAllBytes(path), S01Fixture.Json)!;
}

internal static class GridComparison
{
    internal static void Verify(GridExpectation expected, SeriesResult actual, IReadOnlyList<GridEvent> events,
        InstrumentRules instrument, ReplayOptions options)
    {
        var pullUpStep = PullUpStep(instrument, options);
        for (var i = 0; i < Math.Max(expected.Events.Length, events.Count); i++)
        {
            var left = i < expected.Events.Length ? expected.Events[i] : null;
            var right = i < events.Count ? events[i] : null;
            var time = Math.Min(left?.TimeMs ?? long.MaxValue, right?.TimeMs ?? long.MaxValue);
            var label = $"{At(time)} событие {i + 1}";
            Check(label, "тип", left?.Kind, right?.Kind);
            Check(label, "время", left!.TimeMs, right!.TimeMs);
            Check(label, "сигнал", left.SignalMs, right.SignalMs);
            Check(label, "начало свечи", left.BarStartMs, right.BarStartMs);
            Check(label, "номер ордера", left.Order, right.Order);
            Check(label, "решение", left.Decision, right.Decision);
            Check(label, "отказ", left.Rejected, right.Rejected);
            Check(label, "неоднозначность", left.Ambiguous, right.Ambiguous);
            Approx(label, "опорная цена", left.Reference, right.Reference);
            Approx(label, "цена до округления", left.RawPrice, right.RawPrice);
            Steps(label, "порог подтяжки", left.PullUpPrice, right.PullUpPrice, pullUpStep);
            Approx(label, "funding", left.FundingPayment, right.FundingPayment);
            Approx(label, "комиссия", left.Fee, right.Fee);
            Steps(label, "количество", left.Quantity, right.Quantity, instrument.QuantityStep);
            if (left.Kind is "placed" or "take" || left is { Kind: "fill", Decision: not "market" }
                || left is { Kind: "plan", Price: not null } && left.Price != left.RawPrice)
                Steps(label, "цена по шагам", left.Price, right.Price, (double)instrument.PriceTick);
            else
                Approx(label, "цена", left.Price, right.Price);
        }

        VerifyResult(expected.Series, actual, instrument, options);
    }

    internal static void VerifyResult(SeriesResult series, SeriesResult actual, InstrumentRules instrument, ReplayOptions options)
    {
        ReplayComparison.Verify(series, actual, instrument, withFundingAndBudget: true);
        for (var i = 0; i < series.Minutes.Count; i++)
        {
            var time = At(series.Minutes[i].TimeMs);
            Check(time, "исполнено уровней", series.Minutes[i].FilledOrders, actual.Minutes[i].FilledOrders);
            Check(time, "активных уровней", series.Minutes[i].ActiveOrders, actual.Minutes[i].ActiveOrders);
        }

        var end = At(series.Minutes[^1].TimeMs);
        if (series.Position is { } leftPosition)
        {
            var rightPosition = actual.Position!;
            Check(end, "исполнено уровней в открытой позиции", leftPosition.FilledOrders, rightPosition.FilledOrders);
            Check(end, "активно уровней в открытой позиции", leftPosition.ActiveOrders, rightPosition.ActiveOrders);
            Steps(end, "следующий лимит", leftPosition.NextOrderPrice, rightPosition.NextOrderPrice, (double)instrument.PriceTick);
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
            var time = At(Math.Min(left.TimeMs, right.TimeMs));
            Check(time, "время отказа", left.TimeMs, right.TimeMs);
            Check(time, "номер отклонённого ордера", left.Order, right.Order);
            Steps(time, "количество отклонённого ордера", left.Quantity, right.Quantity, instrument.QuantityStep);
        }
    }

    private static double PullUpStep(InstrumentRules instrument, ReplayOptions options) =>
        options is { Side: "SHORT", Calculation: "Full Candle", FirstOrderOffset: > 0, Grid.Mode: "CUSTOM" }
        && instrument.PriceScale is { } scale ? Math.Pow(10, -scale) : (double)instrument.PriceTick;

    private static string At(long time) => DateTimeOffset.FromUnixTimeMilliseconds(time).ToString("O");

    private static void Steps(string time, string field, double? left, double? right, double step)
    {
        if (left is null || right is null)
        {
            Check(time, field, left, right);
            return;
        }
        var a = left.Value / step;
        var b = right.Value / step;
        Assert.True(Math.Abs(a - Math.Round(a)) <= 1e-8 && Math.Abs(b - Math.Round(b)) <= 1e-8
            && Math.Round(a) == Math.Round(b), Message(time, field, left, right));
    }

    private static void Approx(string time, string field, double? left, double? right)
    {
        if (left is null || right is null)
            Check(time, field, left, right);
        else
            Assert.True(Math.Abs(left.Value - right.Value) <= S01Fixture.MoneyTolerance, Message(time, field, left, right));
    }

    private static void Check<T>(string time, string field, T left, T right) =>
        Assert.True(EqualityComparer<T>.Default.Equals(left, right), Message(time, field, left, right));

    private static string Message<T>(string time, string field, T left, T right) =>
        FormattableString.Invariant($"{time} | {field} | Python: {(object?)left ?? "нет"} | C#: {(object?)right ?? "нет"}");
}
