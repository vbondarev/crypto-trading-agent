using static Simulator.Application.Studies.PriceStructure;

namespace Simulator.Application.Studies;

using Research = Simulator.Contracts.Studies.Research;

internal static partial class Comparisons
{
    internal const string Turn = "Разворот";
    internal sealed record Pair(int Id, int Group, Prediction Forecast, decimal BaseLoss, decimal Loss, bool Common,
        decimal? Reference = null, decimal? Observed = null, string? Context = null);
    internal sealed record Score(int Block, int Total, int Available, int Matched, int Common, int Groups,
        decimal? BaseLoss, decimal? Loss, Dictionary<string, int> Excluded, Pair[] Pairs,
        Dictionary<string, decimal> Sensitivity, int Unmarked, string? Reason)
    {
        public decimal? Gain => BaseLoss - Loss;
        public decimal? PairGain => Pairs.Select(p => p.Group).Distinct().Take(2).Count() < 2
            ? null : Mean(Pairs, p => p.BaseLoss - p.Loss);
    }
    internal sealed record Row(Slice Slice, string Family, string Variant, Score[] Blocks, bool Candidate,
        string? Reason, int? Rank = null, decimal[]? Range = null);
    internal sealed record Study(ComparisonCard? Card, string? Restriction, long[] Cuts, Dictionary<string, Inventory> Inventory,
        Anchor[] Anchors, Row[] Rows)
    {
        public int Candidates => Rows.Count(r => r.Candidate);
        public string Summary => $"Сравнения · {Anchors.Length} наблюдений, {Rows.Length} вариантов по срезам, " +
            $"{Candidates} кандидатов для задачи 9. " + (Restriction != null ? Restriction + "." : (Candidates == 0 ? "Нет прошедших все условия вариантов." :
                "Предварительная оценка внутри подбора.")) + " Независимый период закрыт.";
    }

    internal static Study Analyze(Research run, Report structure, Outcomes.Study events, StructureOptions options,
        Dictionary<string, Input> inputs, CancellationToken token)
    {
        var anchors = new List<Anchor>();
        var attempts = new List<Trial>();
        var inventory = new Dictionary<string, Inventory>();
        var features = new List<Feature>();
        foreach (var s in structure.Scales)
        {
            var data = Collect(structure.Symbol, s, events.Scales[s.Name], inputs[s.Name], options,
                structure.Start, structure.End, events.Delisting, anchors, attempts, token);
            features.AddRange(data.Features);
            inventory.Add(s.Name, data);
        }
        var restriction = ComparisonPolicy.Restriction(run, options);
        var cuts = ComparisonPolicy.Cuts(structure.Start, structure.End);
        var ends = structure.Scales.SelectMany(s => s.Legs).ToDictionary(l => l.Id, l => l.End);
        var frames = Enumerable.Range(1, 4).Select(b => new Frame(anchors, cuts[b], cuts[b + 1], token, ends)).ToArray();
        var rows = new List<Row>();
        foreach (var family in attempts.GroupBy(t => (t.Anchor.Slice, t.Family)))
        {
            token.ThrowIfCancellationRequested();
            var variants = family.GroupBy(t => t.Variant).ToDictionary(v => v.Key, v => v.ToArray());
            var scores = variants.Keys.ToDictionary(k => k, _ => new List<Score>());
            for (var block = 1; block <= 4; block++)
            {
                var frame = frames[block - 1];
                var sets = variants.ToDictionary(kv => kv.Key, kv => frame.Evaluate(kv.Value, options.Comparison,
                    t => features[t.Anchor.Id], token));
                var comparable = sets.Values.Where(set => set.Pairs.Count > 0).ToArray();
                var common = comparable.SelectMany(set => set.Pairs).Select(p => p.Id).ToHashSet();
                foreach (var set in comparable)
                {
                    common.IntersectWith(set.Pairs.Select(p => p.Id));
                }
                if (family.Key.Family == Turn)
                {
                    // Доступность направления всей сетки обязательна даже когда у одной
                    // модели нет второй категории в обучении.
                    common.ExceptWith(family.Where(t => t.Value == null).Select(t => t.Anchor.Id));
                }

                foreach (var (key, set) in sets)
                {
                    scores[key].Add(Summarize(block, set, common, anchors, options.Comparison));
                }
            }
            var results = scores.Select(kv => Decide(family.Key.Slice, family.Key.Family, kv.Key,
                kv.Value.ToArray(), restriction, options.Comparison)).ToArray();
            rows.AddRange(family.Key.Family == Turn ? Rank(results, restriction, options.Comparison.Effect) : results);
        }
        return new(run.Comparison, restriction, cuts, inventory, [.. anchors], [.. rows]);
    }

    internal sealed record Sample(int Total, int Available, Dictionary<string, int> Excluded, List<Pair> Pairs);

    // Связи для обучения и отчёта вычисляются независимо на своих отсечках.
    internal sealed class Frame
    {
        private readonly long from;
        private readonly long until;
        private readonly HashSet<int> train;
        private readonly Dictionary<int, int> groups;
        private readonly HashSet<int> contaminated;

        public Frame(List<Anchor> rows, long left, long right, CancellationToken token, Dictionary<int, long>? ends = null)
        {
            from = left;
            until = right;
            Dictionary<int, int> Groups(long time)
            {
                var links = new List<Outcomes.Link>();
                var shared = new List<(int, int)>();
                var roots = new Dictionary<string, int>();
                foreach (var a in rows.Where(a => a.EventKnown < time && a.Time < time))
                {
                    if (a.Root != null && !roots.TryAdd(a.Root, links.Count))
                    {
                        shared.Add((links.Count, roots[a.Root]));
                    }

                    links.Add(new(a.Slice.Scale, a.Slice.Kind, a.Id, a.Time, Math.Min(a.End, time), [.. a.Legs.Values], links.Count));
                }
                return Outcomes.Components(links, shared, token).ToDictionary(l => l.Index, l => l.Group);
            }
            var previous = Groups(left);
            var open = previous.Where(p => rows[p.Key].End >= left || !(rows[p.Key].Known < left) ||
                    ends != null && rows[p.Key].Legs.Values.Any(id => ends[id] >= left))
                .Select(p => p.Value).ToHashSet();
            train = previous.Where(p => !open.Contains(p.Value) && rows[p.Key].Missing == null).Select(p => p.Key).ToHashSet();
            groups = Groups(right);
            contaminated = train.Select(i => groups[i]).ToHashSet();
        }

        internal bool Training(int id) => train.Contains(id);

        public Sample Evaluate(Trial[] trials, ComparisonPolicy policy, Func<Trial, Feature> feature, CancellationToken token)
        {
            var training = trials.Where(t => train.Contains(t.Anchor.Id) && t.Missing == null)
                .ToLookup(t => t.Context);
            var result = new List<Pair>();
            var excluded = new Dictionary<string, int>();
            var total = 0;
            var available = 0;
            foreach (var t in trials)
            {
                token.ThrowIfCancellationRequested();
                var a = t.Anchor;
                if (a.Time < from || a.Time >= until)
                {
                    continue;
                }

                total++;
                if (t.Value != null)
                {
                    available++;
                }

                var reason = t.Missing ?? (a.End >= until || !(a.Known < until) || a.Decision >= until ? "Граница блока" :
                    contaminated.Contains(groups[a.Id]) ? "Связь с обучением" : null);
                if (reason == null)
                {
                    var estimate = Predict(training[t.Context].ToArray(), t, Math.Max(1, policy.MinHistory), feature);
                    if (estimate != null)
                    {
                        var answer = a.Answer!.Value;
                        result.Add(new(a.Id, groups[a.Id], estimate, Loss(estimate.Base, answer), Loss(estimate.Value, answer),
                            false, t.Base, t.Value, t.Context));
                        continue;
                    }
                    reason = "Нет сопоставимых групп или истории";
                }
                excluded[reason] = excluded.GetValueOrDefault(reason) + 1;
            }
            return new(total, available, excluded, result);
        }
    }

    internal static decimal Mean(IEnumerable<Pair> pairs, Func<Pair, decimal> measure) =>
        pairs.GroupBy(p => p.Group).Average(g => g.Average(measure));

    internal static Score Summarize(int block, Sample set, HashSet<int> common, List<Anchor> rows, ComparisonPolicy policy)
    {
        var pairs = set.Pairs.Select(p => p with { Common = common.Contains(p.Id) }).ToArray();
        var matched = pairs.Where(p => p.Common).ToArray();
        var groups = matched.Select(p => p.Group).Distinct().Count();
        var marked = matched.Where(p => RequiredTracks.All(rows[p.Id].Legs.ContainsKey)).ToArray();
        var sensitivity = new Dictionary<string, decimal>();
        if (marked.Select(p => p.Group).Distinct().Count() >= 2)
        {
            foreach (var rule in RequiredTracks)
            {
                sensitivity[rule] = marked.GroupBy(p => p.Group).Average(g =>
                    g.GroupBy(p => rows[p.Id].Legs[rule]).Average(leg => leg.Average(p => p.BaseLoss - p.Loss)));
            }
        }
        var reason = groups < 2 ? "Меньше двух групп" :
            groups < policy.MinGroups || matched.Length < set.Total * policy.Coverage ? "Мало покрытия" :
            set.Excluded.Keys.Any(k => k is "Нет сопоставимого контекста" or "Режим рынка неизвестен")
                ? "Систематические пропуски" : null;
        if (matched.Length < pairs.Length)
        {
            set.Excluded["Вне общего покрытия"] = pairs.Length - matched.Length;
        }
        return new(block, set.Total, set.Available, pairs.Length, matched.Length, groups,
            groups < 2 ? null : Mean(matched, p => p.BaseLoss), groups < 2 ? null : Mean(matched, p => p.Loss),
            set.Excluded, pairs, sensitivity, matched.Length - marked.Length, reason);
    }

    internal static Row Decide(Slice slice, string family, string variant, Score[] blocks, string? restriction, ComparisonPolicy policy)
    {
        var reason = restriction ?? blocks.FirstOrDefault(b => b.Reason != null)?.Reason ??
            (blocks.Any(b => !(b.Gain > 0)) ? "Нет положительного выигрыша во всех блоках" :
            blocks[^1].Gain < policy.Effect ? "Ниже минимального эффекта" :
            slice.Scale is "H1" or "M15" && blocks.Any(b => b.Sensitivity.Count == 0 || b.Sensitivity.Values.Any(x => x <= 0))
                ? "Недостаток разметки или смена знака" : null);
        return new(slice, family, variant, blocks, family != Turn && reason == null, reason);
    }

    internal static Row[] Rank(Row[] source, string? restriction, decimal effect)
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var grid = StructureOptions.TurnGrid;
        var rows = source.OrderBy(r => decimal.Parse(r.Variant, culture)).ToArray();
        if (restriction != null || rows.Any(r => r.Slice.Market == "?") ||
            !rows.Select(r => decimal.Parse(r.Variant, culture)).SequenceEqual(grid))
        {
            return rows.Select(r => r with { Reason = restriction ?? "Нет общей сетки или режима" }).ToArray();
        }

        decimal? Metric(Row r) => r.Blocks.Take(3).All(b => b.Reason == null && b.Gain != null)
            ? r.Blocks.Take(3).Min(b => b.Gain) : null;
        var order = rows.Select(Metric).OfType<decimal>().Distinct().OrderDescending().ToArray();
        if (rows.Count(r => Metric(r) != null) < 2)
        {
            return rows.Select(r => r with { Reason = r.Reason ?? "Меньше двух сопоставимых порогов" }).ToArray();
        }

        for (var i = 0; i < rows.Length; i++)
        {
            if (Metric(rows[i]) is not decimal value)
            {
                continue;
            }

            var late = rows[i].Blocks[^1];
            rows[i] = rows[i] with { Rank = Array.IndexOf(order, value) + 1,
                Reason = late.Reason ?? (value > 0 && late.Gain >= effect ? null : "Нет устойчивого прироста") };
        }
        for (var i = 0; i < rows.Length;)
        {
            var first = i;
            while (i < rows.Length && rows[i].Rank != null && rows[i].Reason == null)
            {
                i++;
            }

            if (i - first >= 2)
            {
                for (var j = first; j < i; j++)
                {
                    rows[j] = rows[j] with { Range = grid[first..i] };
                }
            }

            i++;
        }
        return rows;
    }
}
