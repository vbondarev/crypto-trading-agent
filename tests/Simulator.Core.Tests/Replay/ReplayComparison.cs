using Simulator.Core.Replay;
using Simulator.Core.Tests.Fixtures;
using Xunit;

namespace Simulator.Core.Tests.Replay;

internal static class ReplayComparison
{
    internal static void Verify(ReplayResult expected, ReplayResult actual, InstrumentRules instrument)
    {
        var e = expected.Trade;
        var a = actual.Trade;
        var entryMs = FirstEvent(e?.EntryMs, a?.EntryMs);
        var exitMs = FirstEvent(e?.ExitMs, a?.ExitMs);

        for (var i = 0; i < Math.Max(expected.Minutes.Count, actual.Minutes.Count); i++)
        {
            var before = i < expected.Minutes.Count ? expected.Minutes[i] : (MinuteState?)null;
            var after = i < actual.Minutes.Count ? actual.Minutes[i] : (MinuteState?)null;
            var minute = FirstEvent(before?.TimeMs, after?.TimeMs);
            if (entryMs <= minute)
            {
                Equal(entryMs, "время входа", e?.EntryMs, a?.EntryMs);
                Equal(entryMs, "сторона", e?.Side, a?.Side);
                Steps(entryMs, "цена входа", e!.EntryPrice, a!.EntryPrice, (double)instrument.PriceTick);
                Steps(entryMs, "объём входа", e.Quantity, a.Quantity, instrument.QuantityStep);
                Money(entryMs, "комиссия входа", e.EntryFee, a.EntryFee);
                entryMs = long.MaxValue;
            }
            if (exitMs <= minute)
            {
                Equal(exitMs, "время выхода", e?.ExitMs, a?.ExitMs);
                Equal(exitMs, "причина выхода", e?.Reason, a?.Reason);
                Equal(exitMs, "исполненные ордера", e!.FilledOrders, a!.FilledOrders);
                if (e.Reason == "TP")
                {
                    Steps(exitMs, "цена выхода", e.ExitPrice, a.ExitPrice, (double)instrument.PriceTick);
                }
                else
                {
                    Money(exitMs, "цена выхода", e.ExitPrice, a.ExitPrice);
                }

                Money(exitMs, "комиссия выхода", e.ExitFee, a.ExitFee);
                Money(exitMs, "валовой PnL", e.PricePnl, a.PricePnl);
                Money(exitMs, "чистый PnL", e.Net, a.Net);
                exitMs = long.MaxValue;
            }

            Equal(minute, "время поминутной оценки", before?.TimeMs, after?.TimeMs);
            Money(minute, "реализованный PnL", before!.Value.Realized, after!.Value.Realized);
            Money(minute, "итог с открытой позицией", before.Value.Equity, after.Value.Equity);
            Steps(minute, "текущий объём", before.Value.Quantity, after.Value.Quantity, instrument.QuantityStep);
            Equal(minute, "Mark", before.Value.MarkPrice, after.Value.MarkPrice);
        }

        var end = expected.Minutes[^1].TimeMs;
        Equal(end, "открытая позиция", expected.Position, actual.Position is { } open
            ? open with { EntryFee = 0, Funding = 0 }
            : null);
        Equal(end, "отложенный вход", expected.EntryDeferred, actual.EntryDeferred);
        Equal(end, "отклонённый вход", expected.EntryRejected, actual.EntryRejected);
        Money(end, "все комиссии", expected.Fees, actual.Fees);
        Money(end, "итог прогона", expected.TotalNet, actual.TotalNet);
    }

    internal static void Verify(SeriesResult expected, SeriesResult actual, InstrumentRules instrument, bool withFundingAndBudget = false)
    {
        var first = expected.Minutes[0].TimeMs - PreparedReplay.MinuteMs;
        Equal(first, "сторона", expected.Side, actual.Side);
        using var left = Events(expected).GetEnumerator();
        using var right = Events(actual).GetEnumerator();
        var index = 0;
        while (true)
        {
            var hasLeft = left.MoveNext();
            var hasRight = right.MoveNext();
            if (!hasLeft && !hasRight)
            {
                break;
            }

            var e = hasLeft ? left.Current : null;
            var a = hasRight ? right.Current : null;
            var time = FirstEvent(e?.Time, a?.Time);
            var label = $"событие #{++index}";
            if (e?.Kind != a?.Kind)
            {
                var missing = a is null || (e is not null && (e.Time, e.Phase).CompareTo((a.Time, a.Phase)) < 0);
                Equal(time, $"{label} тип", missing ? e?.Kind : null, missing ? null : a?.Kind);
            }
            Equal(time, $"{label} время", e!.Time, a!.Time);
            label += $" {e.Kind} #{e.Number}";
            Equal(time, $"{label} номер", e.Number, a.Number);
            switch (e.Value)
            {
                case ClosedTrade trade:
                    var other = (ClosedTrade)a.Value;
                    if (e.Kind == "вход")
                    {
                        Equal(time, $"{label} сторона", trade.Side, other.Side);
                        Money(time, $"{label} цена", trade.EntryPrice, other.EntryPrice);
                        Steps(time, $"{label} объём", trade.Quantity, other.Quantity, instrument.QuantityStep);
                        Money(time, $"{label} комиссия", trade.EntryFee, other.EntryFee);
                    }
                    else
                    {
                        Equal(time, $"{label} причина", trade.Reason, other.Reason);
                        Equal(time, $"{label} исполнения", trade.FilledOrders, other.FilledOrders);
                        if (trade.Reason == "TP")
                        {
                            Steps(time, $"{label} цена", trade.ExitPrice, other.ExitPrice, (double)instrument.PriceTick);
                        }
                        else
                        {
                            Money(time, $"{label} цена", trade.ExitPrice, other.ExitPrice);
                        }

                        Money(time, $"{label} комиссия", trade.ExitFee, other.ExitFee);
                        Money(time, $"{label} валовой PnL", trade.PricePnl, other.PricePnl);
                        Money(time, $"{label} Net", trade.Net, other.Net);
                        if (withFundingAndBudget)
                        {
                            Money(time, $"{label} funding", trade.Funding, other.Funding);
                        }
                    }
                    break;
                case SignalOutcome signal:
                    Equal(time, $"{label} причина", signal.Reason, ((SignalOutcome)a.Value).Reason);
                    break;
                case MinuteState minute:
                    var snapshot = (MinuteState)a.Value;
                    Equal(time, $"{label} Mark", minute.MarkPrice, snapshot.MarkPrice);
                    Steps(time, $"{label} объём", minute.Quantity, snapshot.Quantity, instrument.QuantityStep);
                    Money(time, $"{label} реализовано", minute.Realized, snapshot.Realized);
                    Money(time, $"{label} итог", minute.Equity, snapshot.Equity);
                    if (withFundingAndBudget)
                    {
                        Money(time, $"{label} funding", minute.Funding, snapshot.Funding);
                        Money(time, $"{label} бюджет", minute.Budget, snapshot.Budget);
                    }
                    break;
                case OpenPosition position:
                    var open = (OpenPosition)a.Value;
                    Money(time, $"{label} цена", position.EntryPrice, open.EntryPrice);
                    Steps(time, $"{label} объём", position.Quantity, open.Quantity, instrument.QuantityStep);
                    if (withFundingAndBudget)
                    {
                        Money(time, $"{label} комиссия входа", position.EntryFee, open.EntryFee);
                        Money(time, $"{label} funding", position.Funding, open.Funding);
                    }
                    break;
            }
        }
        var end = expected.Minutes[^1].TimeMs;
        if (expected.Position is { } remaining)
        {
            Money(end, "открытый Net", remaining.Net, actual.Position!.Net);
        }

        Equal(end, "пропущенные сигналы", expected.Missed, actual.Missed);
        Equal(end, "заблокированные повторы", expected.SameBarReentriesBlocked, actual.SameBarReentriesBlocked);
        Money(end, "комиссии", expected.Fees, actual.Fees);
        if (withFundingAndBudget)
        {
            Money(end, "весь funding", expected.Funding, actual.Funding);
            Money(end, "итоговый бюджет", expected.FinalBudget, actual.FinalBudget);
        }
        Money(end, "реализовано", expected.Realized, actual.Realized);
        Money(end, "итог", expected.TotalNet, actual.TotalNet);
    }

    private sealed record Event(long Time, int Phase, string Kind, int Number, object Value);

    private static IEnumerable<Event> Events(SeriesResult result)
    {
        var events = new List<Event>();
        for (var i = 0; i < result.Trades.Count; i++)
        {
            var trade = result.Trades[i];
            events.Add(new(trade.EntryMs, 2, "вход", i + 1, trade));
            events.Add(new(trade.ExitMs, 0, "выход", i + 1, trade));
        }
        if (result.Position is { } open)
        {
            events.Add(new(open.EntryMs, 2, "остаток", result.Trades.Count + 1, open));
        }

        events.AddRange(result.Signals.Select((s, i) => new Event(s.TimeMs, 1, "сигнал", i + 1, s)));
        events.AddRange(result.Minutes.Select((m, i) => new Event(m.TimeMs, 3, "минута", i + 1, m)));
        return events.OrderBy(e => e.Time).ThenBy(e => e.Phase);
    }

    private static long FirstEvent(long? expected, long? actual) =>
        Math.Min(expected ?? long.MaxValue, actual ?? long.MaxValue);

    private static void Steps(long minute, string field, double expected, double actual, double step)
    {
        var expectedSteps = Math.Round(expected / step);
        var actualSteps = Math.Round(actual / step);
        Check(minute, field, expected, actual, expectedSteps == actualSteps
            && Math.Abs(expected / step - expectedSteps) <= 1e-8
            && Math.Abs(actual / step - actualSteps) <= 1e-8);
    }

    private static void Money(long minute, string field, double expected, double actual) =>
        Check(minute, field, expected, actual, Math.Abs(expected - actual) <= S01Fixture.MoneyTolerance);

    private static void Equal<T>(long minute, string field, T expected, T actual) =>
        Check(minute, field, expected, actual, EqualityComparer<T>.Default.Equals(expected, actual));

    private static void Check<T>(long minute, string field, T expected, T actual, bool matches)
    {
        if (!matches)
        {
            throw new Mismatch(minute, FormattableString.Invariant(
                $"{DateTimeOffset.FromUnixTimeMilliseconds(minute):O} | {field} | Эталон: {(object?)expected ?? "нет"} | C#: {(object?)actual ?? "нет"}"));
        }
    }

    internal sealed class Mismatch(long time, string message) : Xunit.Sdk.XunitException(message)
    {
        internal long Time { get; } = time;
    }
}
