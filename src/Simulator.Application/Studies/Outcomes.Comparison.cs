using static Simulator.Application.Studies.PriceStructure;

namespace Simulator.Application.Studies;

internal static partial class Outcomes
{
    internal sealed record Score(int Method, int TP, int FP, int FN, int TN, decimal[] Loss,
        decimal? Precision, decimal? Recall, int Missing, int Late, decimal? Delay, decimal? Before,
        int Followed, int Achieved, decimal? Favorable, decimal? Adverse);
    internal sealed record Boundary(int Left, int Right, int Numerator, int Denominator, string State);
    internal sealed record Ranking(decimal? From, decimal? To, decimal At, int[][] Order);
    internal sealed record Contrast(string Rule, int H, decimal B, int Total, int N, int[] Excluded, Dictionary<string, int>[] Reasons,
        Score[] Scores, Boundary[] Pairs, Ranking[] Order, decimal[][] Differences);

    internal static IEnumerable<Contrast> CompareBounces(Bounce[] rows, Scale scale, StructureOptions options)
    {
        var zones = scale.Zones.ToDictionary(z => z.Version);
        int[][] sets = [[0], [1], [2], [0, 1], [0, 2], [1, 2], [0, 1, 2]];
        foreach (var group in rows.GroupBy(r => (zones[scale.Contacts[r.Contact].Version].Rule, r.H, r.B)))
        {
            foreach (var set in sets)
            {
                yield return CompareSet(group.Key.Rule, group.Key.H, group.Key.B, [.. group], set, options.Costs);
            }
        }
    }

    internal static Contrast CompareSet(string rule, int h, decimal b, Bounce[] rows, int[] set, StructureOptions.Cost[] costs)
    {
        var shared = rows.Where(x => set.All(k => x.Methods[k].Classification != null)).ToArray();
        var excluded = set.Select(k => rows.Count(r => r.Methods[k].Classification == null)).ToArray();
        var reasons = set.Select(k => rows.Where(r => r.Methods[k].Classification == null)
            .GroupBy(r => r.Methods[k].Reason ?? "order").ToDictionary(g => g.Key, g => g.Count())).ToArray();
        var n = shared.Length;
        var scores = new List<Score>();
        foreach (var k in set)
        {
            var methods = shared.Select(r => r.Methods[k]).ToArray();
            int Count(string key) => methods.Count(x => x.Classification == key);
            var (tp, fp, fn, tn) = (Count("TP"), Count("FP"), Count("FN"), Count("TN"));
            var signals = (set.Length == 1 ? rows : shared).Where(r => r.Methods[k].Signal != null)
                .Select(r => (r.Start, S: r.Methods[k].Signal!)).ToArray();
            scores.Add(new(k, tp, fp, fn, tn,
                n == 0 ? [] : costs.Select(w => (w.Miss * fn + w.FalseSignal * fp) / n).ToArray(),
                tp + fp == 0 ? null : (decimal)tp / (tp + fp), tp + fn == 0 ? null : (decimal)tp / (tp + fn),
                methods.Count(m => m.Signal == null), methods.Count(m => m.Signal != null && m.Classification == "FN"),
                signals.Average(x => (decimal?)(x.S.Index - x.Start)), signals.Average(x => x.S.Before),
                signals.Count(x => x.S.Continued != null), signals.Count(x => x.S.Continued == true),
                signals.Average(x => x.S.Favorable), signals.Average(x => x.S.Adverse)));
        }
        var pairs = new List<Boundary>();
        var differences = new List<decimal[]>();
        var order = new List<Ranking>();
        if (n > 0 && set.Length > 1)
        {
            foreach (var left in scores)
            {
                foreach (var right in scores.Where(r => r.Method > left.Method))
                {
                    var x = right.FN - left.FN;
                    var y = left.FP - right.FP;
                    pairs.Add(new(left.Method, right.Method, x, y,
                        x == 0 && y == 0 ? "equal" : Math.Sign(x) * Math.Sign(y) > 0 ? "switch" : "none"));
                    differences.Add(left.Loss.Zip(right.Loss, (a, d) => a - d).ToArray());
                }
            }
            // Keep the rational form at each crossing so e.g. 1/3 is an exact tie.
            void Rank(decimal? from, decimal? to, decimal numerator, decimal denominator) =>
                order.Add(new(from, to, numerator / denominator,
                    scores.GroupBy(s => s.FN * denominator + s.FP * numerator).OrderBy(g => g.Key)
                        .Select(g => g.Select(x => x.Method).ToArray()).ToArray()));
            var previous = 0m;
            foreach (var point in pairs.Where(p => p.State == "switch")
                .GroupBy(p => (decimal)p.Numerator / p.Denominator).OrderBy(p => p.Key))
            {
                Rank(previous, point.Key, previous + point.Key, 2);
                Rank(point.Key, point.Key, Math.Abs(point.First().Numerator), Math.Abs(point.First().Denominator));
                previous = point.Key;
            }
            Rank(previous, null, previous + 1, 1);
        }
        return new(rule, h, b, rows.Length, n, excluded, reasons, [.. scores], [.. pairs], [.. order], [.. differences]);
    }
}
