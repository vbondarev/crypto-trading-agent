using Simulator.Core;
using Xunit;

namespace Simulator.Core.Tests;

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
                Steps(exitMs, "цена выхода", e.ExitPrice, a.ExitPrice, (double)instrument.PriceTick);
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
        Equal(end, "открытая позиция", expected.Position, actual.Position);
        Equal(end, "отложенный вход", expected.EntryDeferred, actual.EntryDeferred);
        Equal(end, "отклонённый вход", expected.EntryRejected, actual.EntryRejected);
        Money(end, "все комиссии", expected.Fees, actual.Fees);
        Money(end, "итог прогона", expected.TotalNet, actual.TotalNet);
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

    private static void Check<T>(long minute, string field, T expected, T actual, bool matches) =>
        Assert.True(matches, FormattableString.Invariant(
            $"{DateTimeOffset.FromUnixTimeMilliseconds(minute):O} | {field} | Python: {(object?)expected ?? "нет"} | C#: {(object?)actual ?? "нет"}"));
}
