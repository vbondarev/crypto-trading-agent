using System.Globalization;
using Simulator.Core.Replay;

namespace Simulator.Core.Veles;

/// <summary>Сравнение с наблюдаемой MPU открытой сделки Veles в режиме Tick Data с одним входом и одним частичным выходом.</summary>
public sealed record VelesTickOpenMpu(decimal InitialFillQuantity, decimal InitialFillPrice,
    decimal MinimumTradeClose, long MinimumTradeCloseMinuteMs, decimal LossUsdt,
    decimal DisplayUsdt, decimal DisplayPercent)
{
    internal static VelesTickOpenMpu? Calculate(PreparedReplay input, OpenPosition? position, IReadOnlyList<GridEvent> trace)
    {
        if (input.Options.Slippage != 0 ||
            position is not { FilledOrders: 1, ExitLegs: [{ Reason: "TP" }] })
        {
            return null;
        }

        var entry = trace.Last(e => e is { Kind: "fill", Decision: "market" } && e.TimeMs == position.EntryMs);
        var lotStep = Exact(input.Instrument.QuantityStep);
        var quantity = decimal.Round(Exact(entry.Quantity!.Value) / lotStep) * lotStep;
        var price = Exact(entry.Price!.Value);
        var minimum = decimal.MaxValue;
        var minimumMinute = entry.BarStartMs!.Value;
        foreach (var candle in input.Trade)
        {
            if (candle.StartMs < entry.BarStartMs.Value)
            {
                continue;
            }

            var close = Exact(candle.Close);
            if (close < minimum)
            {
                minimum = close;
                minimumMinute = candle.StartMs;
            }
        }

        var loss = Math.Max(0, (price - minimum) * quantity);
        return new(quantity, price, minimum, minimumMinute, loss,
            decimal.Round(-loss, 2, MidpointRounding.ToZero),
            decimal.Round(-loss / (price * quantity) * 100, 2, MidpointRounding.ToZero));
    }

    private static decimal Exact(double value) =>
        decimal.Parse(value.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
}
