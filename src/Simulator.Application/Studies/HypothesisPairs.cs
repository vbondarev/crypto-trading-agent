using static Simulator.Application.Studies.Comparisons;
using static Simulator.Application.Studies.HypothesisCatalog;
using static Simulator.Application.Studies.PriceStructure;

namespace Simulator.Application.Studies;

internal static partial class HypothesisPairs
{
    internal sealed record Observation(int Id, decimal Baseline, decimal Variant, decimal Left, decimal Right,
        string Control, decimal? Miss = null, decimal? False = null, string? Cluster = null)
    {
        public decimal Gain => Left - Right;
    }

    internal sealed record Series(int Total, Observation[] Pairs, Dictionary<string, int> Excluded,
        string[] Warnings, string[]? Evidence = null)
    {
        public string[] Instability { get; init; } = [];
    }

    internal static decimal?[] RsiValues(InferenceOptions p, Scale scale, List<Bar> bars, ComparisonFeatures.Values[] values,
        int i, long decision)
    {
        if (i < 1 || values[i].Rsi is not decimal r || values[i - 1].Rsi is not decimal previous ||
            bars[i].Time != bars[i - 1].Closed || bars[i].Known > decision || bars[i - 1].Known > decision)
        {
            return [null, null, null, null];
        }
        var duration = 0;
        for (var j = i; j >= 0 && values[j].Rsi is decimal x && x >= p.RsiLow && x <= p.RsiHigh; j--)
        {
            if (bars[j].Known > decision || j < i && bars[j].Closed != bars[j + 1].Time)
            {
                break;
            }
            duration++;
        }
        var last = scale.Points.LastOrDefault(x => x.Known <= decision);
        var prior = last == null ? null : scale.Points.LastOrDefault(x => x.Top == last.Top && x.Known < last.Known);
        decimal? divergence = null;
        if (last != null && prior != null)
        {
            var a = bars.FindIndex(x => x.Time == prior.Time);
            var b = bars.FindIndex(x => x.Time == last.Time);
            if (a >= 0 && b > a && values[a].Rsi is decimal start && values[b].Rsi is decimal end &&
                bars[b].Time - bars[a].Time == (b - a) * scale.Interval && bars[a].Known <= decision && bars[b].Known <= decision)
            {
                divergence = (last.Price - prior.Price) * (end - start) < 0 ? 1 : 0;
            }
        }
        return [r - previous, duration, divergence, previous <= p.RsiLow && r > p.RsiLow ? 1 :
            previous >= p.RsiHigh && r < p.RsiHigh ? -1 : 0];
    }

    // Глобальные связи вычисляются после фиксации прогнозов. В обучение эти номера не поступают.
    internal sealed partial class Population
    {
        private readonly Study utility;
        private readonly ComparisonPolicy policy;
        private readonly Frame[] frames;
        private readonly HashSet<int>[] polluted;
        private readonly Dictionary<Slice, List<Anchor>> slices = [];
        private readonly Dictionary<Test, Row> original;
        private readonly Dictionary<string, Scale> scales;
        private readonly Outcomes.Study episodes;
        private readonly NewsAnalysis.Report news;
        private readonly InferenceOptions settings;
        private readonly Feature[] features;
        private readonly CancellationToken token;
        public Dictionary<int, int> Groups { get; }
        public Outcomes.Link[] Links { get; }
        public LevelLog[] Decisions { get; }
        public Anchor[] Anchors => utility.Anchors;
        public long[] Cuts => utility.Cuts;
        public int AllGroups(Comparisons.Slice slice) => slices[slice].Where(a => a.Time >= Cuts[1])
            .Select(a => Groups[a.Id]).Distinct().Count();

        internal Population(Study study, Report report, Outcomes.Study events, NewsAnalysis.Report publications,
            StructureOptions options, CancellationToken cancellation)
        {
            utility = study;
            settings = options.Inference;
            policy = options.Comparison;
            episodes = events;
            news = publications;
            token = cancellation;
            scales = report.Scales.ToDictionary(s => s.Name);
            original = study.Rows.ToDictionary(r => new Test(r.Slice, r.Family, r.Variant));
            features = report.Scales.SelectMany(s => study.Inventory[s.Name].Features).ToArray();
            // Учитываем и полный H, когда наблюдаемая реакция оборвалась раньше.
            var spans = Anchors.GroupBy(a => (a.Slice.Scale, a.Slice.Kind, a.Source))
                .ToDictionary(g => g.Key, g => g.Max(a => a.End));
            var rows = events.Links.Select((l, i) => l with
            {
                Group = i, End = Math.Min(report.End, Math.Max(l.End, spans.GetValueOrDefault((l.Scale, l.Kind, l.Index)))),
            }).ToList();
            Links = Outcomes.Components(rows, events.Links.Select((l, i) => (i, l.Group)).ToList(), token);
            var links = Links.ToDictionary(l => (l.Scale, l.Kind, l.Index), l => l.Group);
            Groups = Anchors.ToDictionary(a => a.Id, a => links[(a.Slice.Scale, a.Slice.Kind, a.Source)]);
            foreach (var a in Anchors)
            {
                Add(a.Slice, a);
                if (a.Slice.Kind == "exit")
                {
                    Add(a.Slice with { Market = "*" }, a);
                }
                if (a.Slice.Kind == "depth")
                {
                    Add(a.Slice with { Parameter = 0 }, a);
                }
            }
            void Add(Slice slice, Anchor a)
            {
                if (!slices.TryGetValue(slice, out var list))
                {
                    slices.Add(slice, list = []);
                }
                list.Add(a);
            }
            var ends = report.Scales.SelectMany(s => s.Legs).ToDictionary(l => l.Id, l => l.End);
            frames = Enumerable.Range(1, 4).Select(b => new Frame([.. Anchors], Cuts[b], Cuts[b + 1], token, ends)).ToArray();
            Decisions = report.Scales.SelectMany(PrepareLevels).ToArray();
            polluted = frames.Select(frame => Anchors.Where(a => frame.Training(a.Id)).Select(a => Groups[a.Id]).ToHashSet()).ToArray();
        }

        public int Part(Anchor a) => Array.FindLastIndex(Cuts, t => a.Time >= t);

        private string? Issue(Anchor a)
        {
            var block = Part(a);
            return a.Missing ?? (block is < 1 or > 4 || a.End >= Cuts[block + 1] || !(a.Known < Cuts[block + 1]) ||
                a.Decision >= Cuts[block + 1] || a.EventKnown >= Cuts[block + 1] ? "Граница блока" :
                polluted[block - 1].Contains(Groups[a.Id]) ? "Поздняя связь с обучением" :
                a.Slice.Market == "?" ? "Режим рынка неизвестен" : null);
        }

        public Series? Read(Test test)
        {
            if (!slices.TryGetValue(test.Slice, out var rows))
            {
                return null;
            }
            var observations = new List<Observation>();
            var exclusions = new Dictionary<string, int>();
            var warnings = new HashSet<string>();
            var evidence = new List<string>();
            var saved = original.GetValueOrDefault(test);
            var pairs = saved?.Blocks.SelectMany(b => b.Pairs).Where(p => p.Common).ToDictionary(p => p.Id);
            var total = 0;
            var levels = test.Family == Activity ? Controls(rows, test, evidence) : null;
            var variables = test.Family is Rsi or Interaction ? Variables(rows, test) : null;
            foreach (var a in rows.Where(a => a.Time >= Cuts[1]))
            {
                token.ThrowIfCancellationRequested();
                total++;
                var reason = Issue(a);
                Observation? point = null;
                if (reason == null)
                {
                    if (pairs != null && pairs.TryGetValue(a.Id, out var pair))
                    {
                        point = new(a.Id, pair.Forecast.Base, pair.Forecast.Value, pair.BaseLoss, pair.Loss, pair.Context ?? "");
                    }
                    else if (variables != null)
                    {
                        point = Forecast(a, variables, test, out reason);
                    }
                    else if (test.Family == Timing)
                    {
                        point = Confirmation(a.Id, episodes.Scales[a.Slice.Scale].Bounces[a.Source], test.Variant);
                        reason = "Неизвестны порядок или исход подтверждения";
                    }
                    else if (levels != null)
                    {
                        point = levels.GetValueOrDefault(a.Id);
                        reason = "Нет предшествующего решения или контроля";
                    }
                }
                if (point == null)
                {
                    var key = reason ?? "Нет общей пары #255";
                    exclusions[key] = exclusions.GetValueOrDefault(key) + 1;
                }
                else
                {
                    observations.Add(point);
                }
            }
            if (saved != null)
            {
                foreach (var b in saved.Blocks)
                {
                    if (b.Reason != null && b.Excluded.Keys.Any(k => k.Contains("контекст") || k.Contains("режим", StringComparison.OrdinalIgnoreCase)))
                    {
                        warnings.Add(b.Reason);
                    }
                }
            }
            var instability = new HashSet<string>();
            if (test.Variant == Products[1])
            {
                NewsChecks(news, observations, Groups, policy.MinGroups, warnings, evidence, instability);
            }
            return new(total, [.. observations], exclusions, [.. warnings], [.. evidence]) { Instability = [.. instability] };
        }
    }

    internal static Observation? Confirmation(int id, Outcomes.Bounce b, string variant)
    {
        var index = Array.IndexOf(Signals, variant);
        var methods = b.Methods;
        if (index < 0 || methods.Skip(index == 2 ? 1 : 0).Any(m => m.Classification == null))
        {
            return null;
        }
        var left = methods[index == 2 ? 1 : 0];
        var right = methods[index == 0 ? 1 : 2];
        static int Cost(Outcomes.Attempt a, string key) => a.Classification == key ? 1 : 0;
        var miss = Cost(left, "FN") - Cost(right, "FN");
        var falsePositive = Cost(left, "FP") - Cost(right, "FP");
        return new(id, left.Signal == null ? 0 : 1, right.Signal == null ? 0 : 1,
            Cost(left, "FN") + Cost(left, "FP"), Cost(right, "FN") + Cost(right, "FP"),
            left.Classification + " → " + right.Classification, miss, falsePositive);
    }
}
