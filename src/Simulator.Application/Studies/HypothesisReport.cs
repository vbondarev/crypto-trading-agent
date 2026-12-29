using static Simulator.Application.Studies.BlockInference;
using static Simulator.Application.Studies.HypothesisCatalog;

using static Simulator.Application.Studies.HypothesisPairs;

namespace Simulator.Application.Studies;

using Research = Simulator.Contracts.Studies.Research;

internal static class HypothesisReport
{
    internal sealed record Card(int Id, int Outcome, string[] Reasons, int Total, int Matched, int Groups,
        int AllGroups, decimal? BaseLoss, decimal? VariantLoss, decimal?[] Parts, Dictionary<string, decimal?> Checks,
        int Lost, int Useful, Estimate[] Intervals, Dictionary<string, int> Excluded, Observation[] Pairs, string[] Evidence)
    {
        public string Execution => Matched == 0 ? "Нет общих пар" : Intervals.Length == 0 ? "Без интервалов" : "Рассчитано";
        public decimal? Coverage => Total > 0 ? (decimal)Matched / Total : null;
        public int Marked { get; init; }
        public decimal? Gain => BaseLoss - VariantLoss;
    }

    internal sealed record Result(string Run, string Revision, string Protocol, string Technical, string Mode,
        string[] Limits, StructureOptions Settings, int M, int Count, int[] Counts, Dictionary<int, Card> Cards,
        Dictionary<long, Block[]> Grids, Dictionary<int, int> Groups)
    {
        public const decimal Alpha = 0.05m;
        public int Sufficient => Count - Counts[3];
        public LevelLog[] Decisions { get; init; } = [];
    }

    internal static Result Evaluate(Research run, Comparisons.Study study, PriceStructure.Report structure, Outcomes.Study events,
        NewsAnalysis.Report news, StructureOptions options, CancellationToken token)
    {
        var policy = options.Comparison;
        var settings = options.Inference;
        var catalog = Enumerate(run.Conditions.Symbol, options).ToArray();
        var m = catalog.Sum(t => t.Family == Activity ? 2 : 1);
        var limits = new List<string>();
        var mode = "Сравнительный";
        if (study.Restriction != null || !settings.Complete || !policy.Complete)
        {
            limits.Add(study.Restriction ?? "Неполная карточка статистики");
            mode = "Описательный";
        }
        if (run.Comparison is not { Exposed: false } || run.PreviousExposure != null)
        {
            limits.Add("Нет доказательства чистоты выборки или ранее раскрывались пересекающиеся данные");
            mode = "Разведочный";
        }
        if (!settings.DependenceVerified || settings.StructuralBreak)
        {
            limits.Add("Зависимость не обоснована или выявлен структурный разрыв");
        }
        if (!Qualified(110, settings.CompleteReports, settings.FalseReports, settings.CoveredReports) ||
            settings.Profile != InferenceOptions.ProfileKey(run, options, m))
        {
            limits.Add("Нет подтверждённой калибровки для этого профиля");
        }
        if (Ranks(m, settings.Repeats) == null)
        {
            limits.Add($"Для m={m} нужно от {4000L * m} повторов, задано {settings.Repeats}");
        }
        var population = new Population(study, structure, events, news, options, token);
        var grids = new Dictionary<long, Block[]>();
        var length = settings.BlockMilliseconds;
        if (length is >= 2 and <= 315576000000)
        {
            foreach (var size in new[] { length, length / 2, length * 2 })
            {
                grids.Add(size, Partition(study.Cuts[1], study.Cuts[5], size,
                    population.Links.Select(l => (l.Group, l.Start, l.End))));
            }
        }
        var cards = new Dictionary<int, Card>();
        var counts = new int[4];
        var budget = settings.Budget;
        for (var index = 0; index < catalog.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var test = catalog[index];
            if (population.Read(test) is not { } series)
            {
                counts[3]++;
                continue;
            }
            var observations = series.Pairs;
            var grouped = observations.GroupBy(v => population.Groups[v.Id]).ToArray();
            var reasons = new List<string>(series.Warnings);
            if (series.Total == 0 || observations.Length < series.Total * policy.Coverage)
            {
                reasons.Add("Недостаточное покрытие");
            }
            if (grouped.Length < Math.Max(2, policy.MinGroups))
            {
                reasons.Add("Мало связанных групп");
            }
            decimal? Average(IEnumerable<Observation> rows, Func<Observation, decimal> read) =>
                rows.GroupBy(v => population.Groups[v.Id]).Select(g => (decimal?)g.Average(read)).Average();
            var parts = Enumerable.Range(1, 4).Select(k =>
            {
                var part = observations.Where(v => population.Part(population.Anchors[v.Id]) == k).ToArray();
                return part.Select(v => population.Groups[v.Id]).Distinct().Count() >= Math.Max(2, policy.MinGroups) ?
                    Average(part, v => v.Gain) : null;
            }).ToArray();
            if (parts.Any(p => p == null))
            {
                reasons.Add("Не все четыре участка оценимы");
            }
            var checks = new Dictionary<string, decimal?>();
            var markedCount = 0;
            if (test.Slice.Scale is "H1" or "M15")
            {
                var rules = new[] { "basic", "atr", "r0", "r1", "r2", "r3", "r4" };
                var marked = observations.Where(o => rules.All(population.Anchors[o.Id].Legs.ContainsKey)).ToArray();
                markedCount = marked.Length;
                foreach (var rule in rules)
                {
                    var track = marked.GroupBy(o => population.Groups[o.Id]).ToArray();
                    checks[rule] = track.Length < Math.Max(2, policy.MinGroups) || marked.Length < series.Total * policy.Coverage
                        ? null : track.Average(g => g.GroupBy(o => population.Anchors[o.Id].Legs[rule]).Average(l => l.Average(o => o.Gain)));
                }
            }
            if (test.Classification)
            {
                checks["2/1"] = Average(observations, o => 2 * o.Miss!.Value + o.False!.Value);
                checks["1/2"] = Average(observations, o => o.Miss!.Value + 2 * o.False!.Value);
            }
            if (checks.Values.Any(v => v == null))
            {
                reasons.Add("Неполная проверка чувствительности");
            }
            var filter = test.Family == Activity;
            var lost = filter ? observations.Count(o => o.Miss < 0) : 0;
            var useful = filter ? observations.Count(o => o.Left == 0) : 0;
            if (filter && (settings.LossLimit is not (>= 0 and <= 1) || useful == 0))
            {
                reasons.Add("Не определена доля потери полезных уровней или лимит");
            }
            var estimates = Array.Empty<Estimate>();
            if (limits.Count == 0 && reasons.Count == 0)
            {
                var cost = grids.Values.Sum(b => b.LongLength) * 2 * settings.Repeats;
                if (cost > budget)
                {
                    reasons.Add($"Остаток бюджета {budget}, требуется {cost}");
                }
                else
                {
                    budget -= cost;
                    var values = grouped.ToDictionary(g => g.Key, g => new Contribution(g.Average(o => o.Gain),
                        g.Count(o => o.Miss < 0), g.Count(o => o.Left == 0)));
                    estimates = grids.Select(g => Calculate(g.Key, g.Value, values, settings, m, filter, token)).ToArray();
                    reasons.AddRange(estimates.Select(x => x.Reason).OfType<string>().Distinct());
                }
            }
            var permitted = !filter || useful > 0 && (decimal)lost / useful <= settings.LossLimit &&
                estimates.All(e => e.Loss?.High <= settings.LossLimit);
            var outcome = Decide(estimates, parts.Concat(checks.Values).OfType<decimal>().ToArray(),
                policy.Effect, limits.Count != 0 || reasons.Count != 0, permitted, series.Instability.Length > 0);
            if (!permitted && useful > 0 && settings.LossLimit != null)
            {
                reasons.Add("Потери полезных уровней не прошли ограничение");
            }
            reasons.AddRange(series.Instability);
            if (outcome != 3)
            {
                reasons.Add(outcome switch
                {
                    0 => "Нижние границы выше порога, знак сохраняется. Проверить направление первым.",
                    2 => "Верхние границы ниже отрицательного порога. Повтор требует нового основания.",
                    _ => "Интервал, знак или ограничение не подтверждают преимущество. Сохранить простую базу.",
                });
            }
            counts[outcome]++;
            cards.Add(index, new(index, outcome, [.. reasons], series.Total, observations.Length, grouped.Length,
                population.AllGroups(test.Slice), Average(observations, o => o.Left), Average(observations, o => o.Right),
                parts, checks, lost, useful, estimates, series.Excluded, observations, series.Evidence ?? []) { Marked = markedCount });
        }
        return new(run.Id, run.DataVersion!, HypothesisCatalog.Version, run.TechnicalDigest!, mode, [.. limits], options,
            m, catalog.Length, counts, cards, grids, population.Groups) { Decisions = population.Decisions };
    }

    internal static int Decide(Estimate[] intervals, decimal[] signs, decimal delta, bool insufficient, bool permitted, bool unstable = false)
    {
        if (insufficient || delta <= 0 || signs.Length < 4 || intervals.Length != 3 ||
            intervals.Any(i => i.Reason != null || i.Effect == null))
        {
            return 3;
        }
        if (unstable)
        {
            return 1;
        }
        if (permitted && signs.All(x => x > 0) && intervals.All(i => i.Effect!.Low > delta))
        {
            return 0;
        }
        return signs.All(x => x < 0) && intervals.All(i => i.Effect!.High < -delta) ? 2 : 1;
    }
}
