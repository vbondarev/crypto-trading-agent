using System.Globalization;

namespace Simulator.Core.Replay;

internal readonly record struct GridOrder(double RawPrice, double Price, double Quantity, bool Rejected, double Allocation);

internal sealed record ReplayGrid(long SignalMs, double Reference, double? PullUpPrice, GridOrder[] Orders)
{
    internal PendingEntry Pending => new(SignalMs, Reference, Orders[0].Price, Orders[0].Quantity, PullUpPrice);

    internal static ReplayGrid Plan(long stamp, double reference, double budget, int side, bool fullCandle,
        ReplayOptions options, GridOptions grid, InstrumentRules instrument)
    {
        var limit = options.FirstOrderOffset > 0;
        var customLimitGrid = fullCandle && grid.Mode == GridCode.Custom && limit;
        var roundUp = side == -1 && !customLimitGrid && grid.LimitRounding != "floor";
        var firstRaw = reference * (limit ? 1 - side * options.FirstOrderOffset : 1 + side * options.Slippage);
        var firstPrice = limit ? RoundPrice(firstRaw, instrument.PriceTick, roundUp) : firstRaw;
        var gridBase = customLimitGrid ? reference : firstPrice;
        var totalWeight = SumWeights(grid.Weights);
        var orders = new GridOrder[grid.Offsets.Length];
        for (var i = 0; i < orders.Length; i++)
        {
            var raw = i == 0 ? firstRaw : gridBase * (1 - side * grid.Offsets[i]);
            var price = i == 0 ? firstPrice : RoundPrice(raw, instrument.PriceTick, roundUp);
            var allocation = budget * options.Leverage * grid.Weights[i] / totalWeight;
            var quantity = price > 0 ? Step(allocation / raw, instrument.QuantityStep, up: false) : 0;
            var cost = quantity * price;
            var rejected = price <= 0 || !double.IsFinite(cost) || (i == 0 && quantity <= 0)
                || quantity < instrument.MinimumQuantity || cost < instrument.MinimumNotional;
            orders[i] = new(raw, price, quantity, rejected, allocation);
        }

        double? pullUp = null;
        if (limit && grid.PullUp is { } pull && !orders.Any(o => o.Rejected))
        {
            if (customLimitGrid && side == -1 && instrument.PriceScale is { } scale)
            {
                pullUp = (double)decimal.Round(AsDecimal(reference) * (1 - AsDecimal(pull)), scale,
                    MidpointRounding.ToPositiveInfinity);
            }
            else
            {
                pullUp = RoundPrice(reference * (1 + side * pull), instrument.PriceTick, side == 1 || customLimitGrid);
            }
        }
        return new(stamp, reference, pullUp, orders);
    }

    internal (string Outcome, bool Ambiguous) Check(Candle candle, int side, bool fullCandle, string priority)
    {
        var limit = Orders[0].Price;
        if (side * (candle.Open - limit) <= 0)
        {
            return ("fill", false);
        }

        if (!fullCandle && PullUpPrice is { } openingThreshold && side * (candle.Open - openingThreshold) >= 0)
        {
            return ("pull_up", false);
        }

        var adverse = side == 1 ? candle.Low : candle.High;
        var favorable = side == 1 ? candle.High : candle.Low;
        var hitLimit = side * (adverse - limit) <= 0;
        var hitPullUp = PullUpPrice is { } threshold && side * ((fullCandle ? candle.Close : favorable) - threshold) >= 0;
        if (!fullCandle && hitLimit && hitPullUp)
        {
            return (priority, true);
        }

        return (hitLimit ? "fill" : hitPullUp ? "pull_up" : "waiting", false);
    }

    internal static double RoundPrice(double value, decimal tick, bool up = false) =>
        Math.Round(Step(value, (double)tick, up), tick.Scale);

    internal static double Step(double value, double step, bool up) =>
        (up ? Math.Ceiling(value / step - 1e-9) : Math.Floor(value / step + 1e-9)) * step;

    private static decimal AsDecimal(double value) => decimal.Parse(value.ToString("R", CultureInfo.InvariantCulture),
        NumberStyles.Float, CultureInfo.InvariantCulture);

    internal static double SumWeights(ReadOnlySpan<double> weights)
    {
        var sum = new CompensatedSum();
        foreach (var weight in weights)
        {
            sum.Add(weight);
        }

        return sum.Value;
    }
}

// The reference sum compensates for contributions lost to rounding, including mixed signs.
internal struct CompensatedSum
{
    private double sum;
    private double correction;

    internal readonly double Value => correction != 0 && double.IsFinite(correction) ? sum + correction : sum;

    internal void Add(double value)
    {
        var next = sum + value;
        correction += Math.Abs(sum) >= Math.Abs(value) ? (sum - next) + value : (value - next) + sum;
        sum = next;
    }
}
