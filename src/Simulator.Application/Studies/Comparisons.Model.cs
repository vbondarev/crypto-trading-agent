using static Simulator.Application.Studies.ComparisonFeatures;

namespace Simulator.Application.Studies;

internal static partial class Comparisons
{
    internal sealed record Prediction(decimal Base, decimal Value, int History, int BaselineCount, int VariantCount);

    internal static Prediction? Predict(Trial[] training, Trial test, int minimum, Func<Trial, Feature>? feature = null)
    {
        if (test.Missing != null || training.Length < minimum)
        {
            return null;
        }

        if (feature != null)
        {
            var controls = test.Family switch
            {
                "Порядок EMA" => new Func<Trial, decimal?>[] { t => feature(t).Indicators.Fast,
                    t => feature(t).Indicators.Slow, t => feature(t).Indicators.FastSlope, t => feature(t).Indicators.SlowSlope },
                "Знак RSI" => [t => feature(t).Indicators.Rsi],
                "Объём" or "Объём до пробоя" when test.Anchor.Slice.Kind == "exit" => [t => feature(t).Excess],
                _ => [],
            };
            foreach (var control in controls)
            {
                var history = training.Select(control).OfType<decimal>().Order().ToArray();
                if (control(test) is not decimal x || history.Length < minimum)
                {
                    return null;
                }

                var limits = Bounds(history);
                if (limits.Low == limits.High && history[0] != history[^1])
                {
                    return null;
                }

                training = training.Where(t => control(t) is decimal v && (limits.Low == limits.High
                    ? x == v : Band(x, limits) == Band(v, limits))).ToArray();
            }
        }
        if (training.Length < minimum || training.Select(t => t.Value).Distinct().Take(2).Count() < 2)
        {
            return null;
        }

        if (test.Logistic)
        {
            var left = Logistic(training, t => t.Base!.Value, test.Base!.Value);
            var right = Logistic(training, t => t.Value!.Value, test.Value!.Value);
            return left.HasValue && right.HasValue
                ? new(left.Value, right.Value, training.Length, training.Length, training.Length) : null;
        }
        Trial[] Group(Func<Trial, decimal?> read, bool band)
        {
            if (!band)
            {
                return training.Where(t => read(t) == read(test)).ToArray();
            }

            var limits = Bounds(training.Select(t => read(t)!.Value).Order().ToArray());
            if (limits.Low == limits.High)
            {
                return [];
            }

            var expected = Band(read(test)!.Value, limits);
            return training.Where(t => Band(read(t)!.Value, limits) == expected).ToArray();
        }
        var baseline = Group(t => t.Base, test.Family == "Шкала движения");
        var variant = Group(t => t.Value, test.Numeric);
        static decimal Rate(Trial[] rows) => (decimal)rows.Count(t => t.Anchor.Answer == true) / rows.Length;
        return baseline.Length >= minimum && variant.Length >= minimum
            ? new(Rate(baseline), Rate(variant), training.Length, baseline.Length, variant.Length) : null;
    }

    // Одномерная логистическая регрессия. Нет конечного решения при разделении классов.
    private static decimal? Logistic(Trial[] rows, Func<Trial, decimal> read, decimal current)
    {
        var yes = rows.Where(t => t.Anchor.Answer == true).Select(read).ToArray();
        var no = rows.Where(t => t.Anchor.Answer == false).Select(read).ToArray();
        if (yes.Length == 0 || no.Length == 0 || yes.Max() <= no.Min() || no.Max() <= yes.Min())
        {
            return null;
        }

        var center = rows.Average(read);
        var width = rows.Max(read) - rows.Min(read);
        double Scale(decimal x) => (double)((x - center) / width);
        static double Probability(double z) => 1 / (1 + Math.Exp(-z));
        double a = 0, b = 0;
        for (var iteration = 0; iteration < 80; iteration++)
        {
            double u = 0, v = 0, w = 0, s = 0, r = 0;
            foreach (var t in rows)
            {
                var x = Scale(read(t));
                var p = Probability(a + b * x);
                var weight = p * (1 - p);
                var error = (t.Anchor.Answer == true ? 1 : 0) - p;
                u += weight;
                v += weight * x;
                w += weight * x * x;
                s += error;
                r += x * error;
            }
            var determinant = u * w - v * v;
            if (!(determinant > 1e-14))
            {
                return null;
            }

            var da = (w * s - v * r) / determinant;
            var db = (u * r - v * s) / determinant;
            a += da;
            b += db;
            if (Math.Abs(da) + Math.Abs(db) < 1e-9)
            {
                return (decimal)Probability(a + b * Scale(current));
            }
        }
        return null;
    }

    internal static decimal Loss(decimal p, bool answer)
    {
        var error = p - (answer ? 1 : 0);
        return error * error;
    }
}
