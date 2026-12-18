using System.Globalization;

namespace Simulator.Core.History;

public readonly record struct TradeTick(decimal TimeSeconds, string Symbol, decimal Price, decimal Quantity);

public readonly record struct TradeTickBatch(long StartMs, IReadOnlyList<TradeTick> Trades);

internal sealed class TradeTickMinute
{
    private readonly TradeTick[] ticks;
    private readonly long startMs;

    internal TradeTickMinute(string symbol, HistoryBar trade, IReadOnlyList<TradeTick> trades, bool includeCandleOpen = false)
    {
        var candle = trade.Prices;
        startMs = candle.StartMs;
        ArgumentNullException.ThrowIfNull(trades);
        if (trades.Count == 0 || !double.IsFinite(trade.Volume) || trade.Volume <= 0)
        {
            throw InvalidMinute("ожидались сделки и положительный объём свечи");
        }

        ticks = trades.ToArray();
        var start = startMs / 1000m;
        var end = start + 60;
        var previous = start;
        var high = 0m;
        var low = decimal.MaxValue;
        var volume = 0m;

        foreach (var tick in ticks)
        {
            if (tick.Symbol != symbol || tick.TimeSeconds < previous || tick.TimeSeconds >= end)
            {
                throw InvalidMinute("неверный рынок, время или порядок сделки");
            }

            if (tick.Price <= 0 || tick.Quantity <= 0)
            {
                throw InvalidMinute("цена и количество должны быть положительными");
            }

            previous = tick.TimeSeconds;
            high = Math.Max(high, tick.Price);
            low = Math.Min(low, tick.Price);
            volume += tick.Quantity;
        }

        if (includeCandleOpen)
        {
            var open = ExactDecimal(candle.Open);
            high = Math.Max(high, open);
            low = Math.Min(low, open);
        }

        if (high != ExactDecimal(candle.High) || low != ExactDecimal(candle.Low)
            || ticks[^1].Price != ExactDecimal(candle.Close) || volume != ExactDecimal(trade.Volume))
        {
            throw InvalidMinute("сделки не совпадают с High, Low, Close и объёмом Trade");
        }
    }

    internal ReadOnlySpan<TradeTick> Trades => ticks;

    internal bool TakePrecedesStop(double take, double stop)
    {
        var takePrice = ExactDecimal(take);
        var stopPrice = ExactDecimal(stop);
        decimal? firstTake = null;
        foreach (var tick in ticks)
        {
            if (tick.Price <= stopPrice)
            {
                return firstTake < tick.TimeSeconds;
            }

            if (firstTake is null && tick.Price >= takePrice)
            {
                firstTake = tick.TimeSeconds;
            }
        }

        return false;
    }

    private InvalidDataException InvalidMinute(string reason) => new($"Trade ticks {startMs}: {reason}.");

    private static decimal ExactDecimal(double value) =>
        decimal.Parse(value.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
}
