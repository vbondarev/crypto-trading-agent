using Simulator.Core.History;

namespace Simulator.Core.Indicators;

/// <summary>Последние значения по хронологическому ряду закрытых свечей без пропусков.</summary>
public sealed record IndicatorSnapshot(
    double? Ema20, double? Ema50, double? Rsi14, double? Atr14, double? Atr14Percent, double? RelativeVolume20)
{
    public static IndicatorSnapshot Calculate(IReadOnlyList<HistoryBar> bars, int intervalMinutes)
    {
        ArgumentNullException.ThrowIfNull(bars);
        ArgumentOutOfRangeException.ThrowIfZero(bars.Count);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(intervalMinutes);

        var closes = new double[bars.Count];
        for (var i = 0; i < bars.Count; i++)
        {
            var candle = bars[i].Prices;
            ClosedSeries.ValidateWeeklyStart(candle.StartMs, intervalMinutes);
            closes[i] = candle.Close;
        }
        double? Latest(string name) =>
            ResearchIndicators.Calculate(ResearchIndicator.Create(name), bars, intervalMinutes)[^1];

        return new(
            ClosedIndicators.Ema(closes, 20)[^1],
            ClosedIndicators.Ema(closes, 50)[^1],
            ClosedIndicators.Rsi(closes, 14)[^1],
            Latest("Average True Range"),
            Latest("Average True Range (%)"),
            Latest("Relative Volume (Previous Median)"));
    }
}
