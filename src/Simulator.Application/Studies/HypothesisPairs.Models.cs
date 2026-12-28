using static Simulator.Application.Studies.Comparisons;
using static Simulator.Application.Studies.HypothesisCatalog;

namespace Simulator.Application.Studies;

internal static partial class HypothesisPairs
{
    internal sealed record Factors(Anchor Anchor, decimal X, decimal Z, string Stratum, string? Cluster = null);

    internal sealed partial class Population
    {
        internal Dictionary<int, Factors> Variables(List<Anchor> rows, Test test)
        {
            var result = new Dictionary<int, Factors>();
            foreach (var a in rows)
            {
                token.ThrowIfCancellationRequested();
                var f = features[a.Id];
                var v = f.Indicators;
                if (a.Missing != null || f.Known > a.Decision || a.Slice.Market == "?")
                {
                    continue;
                }
                var trend = f.Trends[Array.IndexOf(ComparisonFeatures.Widths, 5)][0];
                var timing = f.Confirmation ? 1 : 0;
                var stratum = a.Slice.Market;
                decimal? x = null, z = null;
                string? cluster = null;
                if (test.Family == Rsi)
                {
                    if (v.PriceSign == null || v.RsiSign == null || v.Rsi == null || trend == null)
                    {
                        continue;
                    }
                    x = v.Rsi;
                    z = f.ExtraRsi?[Array.IndexOf(RsiRules, test.Variant)];
                    stratum += $"/{trend}/{timing}/{v.PriceSign}/{v.RsiSign}";
                }
                else
                {
                    switch (Array.IndexOf(Products, test.Variant))
                    {
                        case 0:
                            var daily = Direction("D1", a.Decision);
                            var four = Direction("H4", a.Decision);
                            if (daily == null || four == null || !stratum.Contains('/'))
                            {
                                continue;
                            }
                            x = daily == four ? 1 : 0;
                            z = stratum.Split('/').Select(m => m.Split('=')[1]).Distinct().Count() == 1 ? 1 : 0;
                            stratum = "Ориентиры";
                            break;
                        case 1:
                            var from = a.Decision - scales[a.Slice.Scale].Interval;
                            if (news.Coverage.Length == 0 || !news.Coverage.All(c => c.Contains(from, a.Decision)))
                            {
                                continue;
                            }
                            var known = news.Events.SelectMany(e => e.Fact.Versions
                                .Where(r => r.Item.Published < a.Decision && r.Available < a.Decision &&
                                    r.Observed < a.Decision && Math.Max(r.Available, r.Observed) >= from)
                                .Select(r => (e.Fact.Key, r.Item.Asset))).Distinct().ToArray();
                            if (known.Length != 1)
                            {
                                continue;
                            }
                            x = known[0].Asset == null ? 0 : 1;
                            z = Math.Sign(stratum.Split('/').Sum(m => int.Parse(m.Split('=')[1])));
                            cluster = known[0].Key;
                            stratum = "Тип события";
                            break;
                        case 2:
                            if (f.Phase == null)
                            {
                                continue;
                            }
                            x = v.Volume;
                            z = f.Excess;
                            stratum += "/" + f.Phase;
                            break;
                        case 3:
                            x = v.Spread;
                            z = trend;
                            break;
                        case 4:
                            x = a.Slice.Parameter;
                            z = v.Relative;
                            break;
                        case 5:
                            if (v.PriceSign == null || v.Rsi == null)
                            {
                                continue;
                            }
                            x = v.Rsi;
                            z = timing;
                            stratum += $"/{v.PriceSign}/{decimal.Floor(v.Rsi.Value / 10)}";
                            break;
                    }
                }
                if (x != null && z != null)
                {
                    result.Add(a.Id, new(a, x.Value, z.Value, stratum, cluster));
                }
            }
            return result;
        }

        private string? Direction(string name, long decision)
        {
            var state = scales.GetValueOrDefault(name)?.Samples.LastOrDefault(s => s.Bar.Known < decision)?.Basic;
            return state is { High: not null, Low: not null } ? state.State : null;
        }

        private Observation? Forecast(Anchor a, Dictionary<int, Factors> rows, Test test, out string? reason)
        {
            reason = "Нет сопоставимых признаков или покрытия";
            if (!rows.TryGetValue(a.Id, out var current))
            {
                return null;
            }
            var part = Part(a);
            var past = rows.Values.Where(x => x.Stratum == current.Stratum && frames[part - 1].Training(x.Anchor.Id)).ToArray();
            reason = "Недостаточно завершённых контрастов в страте";
            if (past.Length < Math.Max(2, policy.MinHistory))
            {
                return null;
            }
            decimal left, right;
            if (test.Family == Rsi)
            {
                var bounds = ComparisonFeatures.Bounds(past.Select(x => x.X).Order().ToArray());
                var group = past.Where(x => ComparisonFeatures.Band(x.X, bounds) == ComparisonFeatures.Band(current.X, bounds)).ToArray();
                var variant = group.Where(x => test.Variant == RsiRules[0] ? decimal.Floor(x.Z) == decimal.Floor(current.Z) :
                    x.Z == current.Z).ToArray();
                if (variant.Length < Math.Max(1, policy.MinHistory) || group.Length == variant.Length || bounds.Low == bounds.High)
                {
                    return null;
                }
                left = group.Average(v => v.Anchor.Answer == true ? 1m : 0);
                right = variant.Average(v => v.Anchor.Answer == true ? 1m : 0);
            }
            else
            {
                var fit = InteractionFit(past, current, token);
                if (fit == null)
                {
                    return null;
                }
                (left, right) = fit.Value;
            }
            var y = a.Answer == true ? 1m : 0;
            return new(a.Id, left, right, (left - y) * (left - y), (right - y) * (right - y),
                FormattableString.Invariant($"{current.Stratum} · x={current.X}, z={current.Z}, n={past.Length}"), Cluster: current.Cluster);
        }
    }

    internal static void NewsChecks(NewsAnalysis.Report news, List<Observation> rows, Dictionary<int, int> groups,
        int minGroups, HashSet<string> warnings, List<string> evidence, HashSet<string> instability)
    {
        if (news.Coverage.Length == 0 || news.Coverage.Any(c => !c.Contains(news.Start, news.End)))
        {
            warnings.Add("Неполное покрытие новостей");
        }
        var full = rows.GroupBy(r => groups[r.Id]).Select(g => g.Average(r => r.Gain)).ToArray();
        if (full.Length == 0)
        {
            warnings.Add("Нет сопоставимых событий");
            return;
        }
        var sign = Math.Sign(full.Average());
        foreach (var group in rows.GroupBy(r => r.Cluster))
        {
            var entry = news.Events.First(e => e.Fact.Key == group.Key);
            var remaining = rows.Where(r => r.Cluster != group.Key).GroupBy(r => groups[r.Id])
                .Select(g => g.Average(r => r.Gain)).ToArray();
            if (entry.Mixed || entry.Reaction.Controls < 2 || entry.Reaction.Placebo == null ||
                remaining.Length < Math.Max(2, minGroups))
            {
                warnings.Add("Нет чистого события, контроля, плацебо или достаточного числа групп без кластера");
            }
            else if (Math.Sign(remaining.Average()) != sign)
            {
                instability.Add("Знак не сохраняется после исключения кластера событий");
            }
            evidence.Add(FormattableString.Invariant($"{entry.Fact.Time} · контроль {entry.Reaction.Controls}, плацебо {entry.Reaction.Placebo?.Price}, без кластера {remaining.Cast<decimal?>().Average()}"));
        }
    }

    // Два одинаково нормированных логита. Единичный штраф только на коэффициенты признаков.
    internal static (decimal Base, decimal Variant)? InteractionFit(Factors[] history, Factors current, CancellationToken token)
    {
        var rows = history.Where(r => r.Stratum == current.Stratum).ToArray();
        if (rows.Select(r => r.Anchor.Answer).Distinct().Count() < 2 ||
            rows.Select(r => (r.X, r.Z)).Distinct().Count() < 4)
        {
            return null;
        }
        var x = rows.Average(r => r.X);
        var z = rows.Average(r => r.Z);
        var dx = rows.Max(r => r.X) - rows.Min(r => r.X);
        var dz = rows.Max(r => r.Z) - rows.Min(r => r.Z);
        if (dx == 0 || dz == 0)
        {
            return null;
        }
        double[] Vector(Factors r)
        {
            var u = (double)((r.X - x) / dx);
            var v = (double)((r.Z - z) / dz);
            return [1, u, v, u * v];
        }
        var inputs = rows.Select(Vector).ToArray();
        var basis = new List<double[]>();
        for (var k = 0; k < 4; k++)
        {
            var column = inputs.Select(r => r[k]).ToArray();
            foreach (var b in basis)
            {
                var dot = column.Zip(b, (a, v) => a * v).Sum();
                for (var i = 0; i < column.Length; i++)
                {
                    column[i] -= b[i] * dot;
                }
            }
            var norm = Math.Sqrt(column.Sum(t => t * t));
            if (norm < 1e-9)
            {
                return null;
            }
            basis.Add(column.Select(t => t / norm).ToArray());
        }
        decimal Fit(int size)
        {
            var beta = new double[size];
            double Probability(double[] input)
            {
                var s = 0d;
                for (var k = 0; k < size; k++)
                {
                    s += input[k] * beta[k];
                }
                return 1 / (1 + Math.Exp(-s));
            }
            for (var iteration = 0; iteration < 160; iteration++)
            {
                token.ThrowIfCancellationRequested();
                var gradient = (double[])beta.Clone();
                gradient[0] = 0;
                for (var i = 0; i < inputs.Length; i++)
                {
                    var error = Probability(inputs[i]) - (rows[i].Anchor.Answer == true ? 1 : 0);
                    for (var k = 0; k < size; k++)
                    {
                        gradient[k] += error * inputs[i][k];
                    }
                }
                for (var k = 0; k < size; k++)
                {
                    beta[k] -= gradient[k] / (rows.Length + 1);
                }
            }
            return (decimal)Probability(Vector(current));
        }
        return (Fit(3), Fit(4));
    }
}
