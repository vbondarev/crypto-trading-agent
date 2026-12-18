using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;
using Simulator.Core.Tests.Replay;

namespace Simulator.Core.Tests.Indicators;

internal static class ClosedSeriesComparison
{
    internal static void Verify(ClosedSeriesFixture fixture, SeriesSnapshot reference, SeriesSnapshot actual)
    {
        ReplayComparison.Mismatch? first = null;
        void Observe(Action compare)
        {
            try
            {
                compare();
            }
            catch (ReplayComparison.Mismatch error)
            {
                if (first is null || error.Time < first.Time)
                {
                    first = error;
                }
            }
        }

        foreach (var tf in fixture.Intervals)
        {
            Observe(() => VerifyCandles(tf, reference.Candles[tf], actual.Candles[tf]));
        }

        for (var i = 0; i < fixture.Specs.Length; i++)
        {
            VerifySeries(fixture.Specs[i], fixture.Queries, reference.Series[i], actual.Series[i], Observe);
        }

        if (first is not null)
        {
            throw first;
        }
    }

    private static void VerifyCandles(int tf, IReadOnlyList<HistoryBar> expected, IReadOnlyList<HistoryBar> actual)
    {
        for (var i = 0; i < Math.Max(expected.Count, actual.Count); i++)
        {
            HistoryBar? a = i < expected.Count ? expected[i] : null;
            HistoryBar? b = i < actual.Count ? actual[i] : null;
            var time = Math.Min(a?.Prices.StartMs ?? long.MaxValue, b?.Prices.StartMs ?? long.MaxValue);
            var site = new Point(time, $"{tf}m Candle");
            Exact(site, "наличие", a.HasValue, b.HasValue);
            var left = a!.Value;
            var right = b!.Value;
            Exact(site, "время", left.Prices.StartMs, right.Prices.StartMs);
            Number(site, "open", left.Prices.Open, right.Prices.Open);
            Number(site, "high", left.Prices.High, right.Prices.High);
            Number(site, "low", left.Prices.Low, right.Prices.Low);
            Number(site, "close", left.Prices.Close, right.Prices.Close);
            Number(site, "volume", left.Volume, right.Volume, scaled: true);
            Number(site, "turnover", left.Turnover, right.Turnover, scaled: true);
        }
    }

    private static void VerifySeries(ClosedIndicatorSpec spec, SeriesQuery[] queries, SeriesOutput expected,
        SeriesOutput actual, Action<Action> observe)
    {
        var label = $"{spec.IntervalMinutes}m {spec.Kind}";
        if (spec.Kind == ClosedValueKind.Candle)
        {
            label += $" {spec.Field}";
        }

        var scaled = spec.Kind == ClosedValueKind.Candle && spec.Field is CandleField.Volume or CandleField.Turnover;
        observe(() =>
        {
            for (var i = 0; i < Math.Max(expected.CloseTimes.Count, actual.CloseTimes.Count); i++)
            {
                long? a = i < expected.CloseTimes.Count ? expected.CloseTimes[i] : null;
                long? b = i < actual.CloseTimes.Count ? actual.CloseTimes[i] : null;
                var site = new Point(Math.Min(a ?? long.MaxValue, b ?? long.MaxValue), label);
                Exact(site, "время закрытия", a, b);
                Number(site, "значение", expected.Values[i], actual.Values[i], scaled);
            }
        });

        observe(() =>
        {
            foreach (var i in Enumerable.Range(0, queries.Length).OrderBy(index => queries[index].TimeMs))
            {
                var query = queries[i];
                Number(new(query.TimeMs, label), $"значение со сдвигом {query.Shift}", expected.Samples[i], actual.Samples[i], scaled);
            }
        });
    }

    private static void Exact<T>(Point site, string field, T left, T right)
    {
        if (!EqualityComparer<T>.Default.Equals(left, right))
        {
            throw Mismatch(site, field, left, right);
        }
    }

    private static void Number(Point site, string field, double? left, double? right, bool scaled = false)
    {
        if (left is null || right is null)
        {
            Exact(site, field, left, right);
            return;
        }
        var tolerance = scaled ? Math.Max(1e-12, Math.Abs(left.Value) * 1e-12) : 1e-9;
        if (!(Math.Abs(left.Value - right.Value) <= tolerance))
        {
            throw Mismatch(site, field, left, right);
        }
    }

    private readonly record struct Point(long Time, string Label);

    private static ReplayComparison.Mismatch Mismatch<T>(Point point, string field, T left, T right) =>
        new(point.Time, FormattableString.Invariant(
            $"{DateTimeOffset.FromUnixTimeMilliseconds(point.Time):O} | {point.Label} | {field} | Эталон: {(object?)left ?? "нет"} | C#: {(object?)right ?? "нет"}"));
}
