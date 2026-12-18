using Analytics.Commands;
using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;
using Simulator.Core.Signals;
using Xunit;

namespace Simulator.Core.Tests.History;

public sealed class WeeklyCandleTests
{
    private const int Week = 7 * 24 * 60;
    private const long MinuteMs = 60_000;
    private static readonly long Start = new DateTimeOffset(2024, 12, 23, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

    private static long Day(int offset) => Start + offset * 1440 * MinuteMs;

    [Fact]
    public void AdjacentWeeksAcrossYearExcludeIncompleteEdgesAndGaps()
    {
        var minutes = Enumerable.Range(-1, 2 * Week + 2).Select(i =>
        {
            var price = i < 0 || i >= 2 * Week ? 900 : i < Week ? 100 : 200;
            var last = (i + 1) % Week == 0;
            return new HistoryBar(new Candle(Start + i * MinuteMs, price, price + 3, price - 2,
                last ? price + 1 : price), 2, price * 2);
        }).ToArray();
        var first = new HistoryBar(new Candle(Start, 100, 103, 98, 101), 20160, 2016000);
        var second = new HistoryBar(new Candle(Day(7), 200, 203, 198, 201), 20160, 4032000);
        Assert.Equal([first, second], ClosedSeries.Aggregate(minutes, Week));
        Assert.Equal(second, Assert.Single(ClosedSeries.Aggregate(minutes.Where(b => b.Prices.StartMs != Day(1)), Week)));
        Assert.Empty(ClosedSeries.Aggregate(minutes.Skip(3 * 1440 + 1).Take(Week), Week));

        var current = minutes.Skip(Week + 1);
        var series = new ClosedSeries(current, new Dictionary<int, HistoryBar[]> { [Week] = [first] });
        Assert.Equal([first, second], series.GetCandles(Week));
        var thursday = new HistoryBar(new Candle(Day(3), 100, 103, 98, 101));
        var invalid = new ClosedSeries(current, new Dictionary<int, HistoryBar[]> { [Week] = [thursday] });
        Assert.Throws<InvalidDataException>(() => invalid.GetCandles(Week));
        Assert.Throws<InvalidDataException>(() => IndicatorSnapshot.Calculate([thursday], Week));
        Assert.Throws<InvalidDataException>(() => IndicatorSnapshot.Calculate([first, thursday, second], Week));
        Assert.Throws<InvalidDataException>(() => HistoricalData.AggregateWarm([thursday], Week, Week));

        var csv = "start_ms,open,high,low,close,volume_base\n" +
            "1734912000000,100,103,98,101,20160\n1735516800000,200,203,198,201,20160\n";
        var result = Analytics.Commands.Indicators.Read(System.Text.Encoding.UTF8.GetBytes(csv),
            "--interval", "1w", "--as-of", "2025-01-06T00:00:00.001Z", "--require-latest");
        Assert.Equal(2, result["candle_count"]!.GetValue<int>());
        Assert.Equal("2024-12-23T00:00:00.000Z", result["first_open_utc"]!.ToString());
        Assert.Equal("2025-01-06T00:00:00.000Z", result["last_close_utc"]!.ToString());
        Assert.Equal(second.Prices.Close, result["close"]!.GetValue<double>());
    }

    [Fact]
    public void WeeklyCloseSignalMatchesMondayOnVelesControlWindow()
    {
        // Синтетические цены закрытия различают четверг 2 января и понедельник 6 января.
        var rows = Enumerable.Range(0, 19 * 1440).Select(i =>
        {
            var price = i >= 9 * 1440 ? 205 : 195;
            return new HistoryBar(new Candle(Start + i * MinuteMs, price, price, price, price));
        });
        var series = new ClosedSeries(rows);
        var close = new ClosedIndicatorSpec(ClosedValueKind.Candle, Week);
        SignalCondition rule = new(new(close), SignalOperator.GreaterThan,
            new(new(ClosedValueKind.Constant) { Constant = 200 }));
        var stage = StrategySignalScheduler.EvaluateClosedWindow(series, [[rule]], Day(9), Day(19), false);

        Assert.Equal(Day(14), Assert.Single(stage.Events));
        Assert.Equal(195d, series.ValueAt(close, Day(14) - 1));
        Assert.Equal(205d, series.ValueAt(close, Day(14)));
        Assert.Equal(205d, series.ValueAt(close, Day(14) + 1));
    }
}
