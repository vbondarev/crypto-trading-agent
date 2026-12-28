using static Simulator.Application.Studies.Comparisons;
using static Simulator.Application.Studies.HypothesisCatalog;
using static Simulator.Application.Studies.PriceStructure;

namespace Simulator.Application.Studies;

internal static partial class HypothesisPairs
{
    // Замкнутые диапазоны индексов свечей вместо дублей по каждому H, B и режиму.
    // Когда к началу части нет истории, серия сохраняет уровень, контроль не оценён.
    internal sealed record LevelLog(string Scale, int Version, Outside[] Closings, Rule[] Rules);
    internal readonly record struct Outside(int First, int Last, int Part, bool Above, bool KeepAge, int Offset);
    internal sealed record Rule(int Part, bool Above, int H, decimal Distance, string Market, int Prior, int Matched,
        bool KeepSeries, bool? KeepControl);

    private sealed record Decision(Outside Closing, Rule? Rule, decimal? Price, bool? Reaction);

    internal sealed partial class Population
    {
        private readonly Dictionary<int, Decision> decisions = [];

        private IEnumerable<LevelLog> PrepareLevels(Scale scale)
        {
            var closings = CloseLog(scale, Cuts, settings, token);
            if (closings.Count == 0)
            {
                yield break;
            }
            var series = new Outcomes.Series(scale, episodes.Delisting, token);
            var anchors = Anchors.Where(a => a.Slice.Scale == scale.Name && a.Slice.Kind == "bounce")
                .ToLookup(a => scale.Contacts[episodes.Scales[scale.Name].Bounces[a.Source].Contact].Version);
            foreach (var zone in scale.Zones.Where(z => z.Rule == "exact"))
            {
                token.ThrowIfCancellationRequested();
                var runs = closings[zone.Version];
                var history = new List<(Anchor A, Outside Closing, decimal? Price, bool? Reaction)>();
                var index = 0;
                foreach (var a in anchors[zone.Version].OrderBy(a => a.Time))
                {
                    var previous = a.Sample - 1;
                    while (index < runs.Count && runs[index].Last < previous)
                    {
                        index++;
                    }
                    if (index >= runs.Count || runs[index].First > previous || runs[index].Above != a.Slice.Up ||
                        scale.Samples[previous].Bar.Closed != a.Time)
                    {
                        continue;
                    }
                    var closing = runs[index];
                    var price = closing.Offset == 0 ? (decimal?)null :
                        zone.Lower + closing.Offset * scale.Samples[previous].Bar.Close * settings.ControlDistance;
                    var current = scale.Samples[a.Sample].Bar;
                    bool? reaction = null;
                    if (price is decimal p && current.Low <= p && current.High >= p &&
                        (closing.Above ? current.Open >= p : current.Open <= p))
                    {
                        reaction = series.Test(-1, a.Sample, a.Slice.H, a.Slice.Parameter, null,
                            zone with { Lower = p, Upper = p }, closing.Above).Reaction;
                    }
                    history.Add((a, closing, price, reaction));
                }

                var rules = new List<Rule>();
                foreach (var slice in history.GroupBy(h => h.A.Slice))
                {
                    var key = slice.Key;
                    for (var part = 0; part <= 4; part++)
                    {
                        var prior = slice.Where(h => part > 0 && h.A.Known < Cuts[part] &&
                            frames[part - 1].Training(h.A.Id)).ToArray();
                        var matched = prior.Where(h => h.Reaction.HasValue).ToArray();
                        Rule? rule = null;
                        if (prior.Length > 0)
                        {
                            var keep = prior.Length < settings.Misses || prior.TakeLast(settings.Misses).Any(h => h.A.Answer == true);
                            bool? control = matched.Length >= Math.Max(1, policy.MinHistory)
                                ? matched.Average(h => (h.A.Answer == true ? 1m : 0) - (h.Reaction == true ? 1m : 0)) >= settings.ControlMargin
                                : null;
                            rule = new(part, key.Up, key.H, key.Parameter, key.Market, prior.Length, matched.Length, keep, control);
                            rules.Add(rule);
                        }
                        foreach (var item in slice.Where(h => h.Closing.Part == part))
                        {
                            decisions.Add(item.A.Id, new(item.Closing, rule, item.Price, item.Reaction));
                        }
                    }
                }
                yield return new(scale.Name, zone.Version, [.. runs], [.. rules]);
            }
        }

        private Dictionary<int, Observation> Controls(List<Anchor> rows, Test test, List<string> evidence)
        {
            var result = new Dictionary<int, Observation>();
            foreach (var a in rows)
            {
                token.ThrowIfCancellationRequested();
                if (!decisions.TryGetValue(a.Id, out var item))
                {
                    continue;
                }
                var rule = item.Rule;
                bool? keep = test.Variant switch
                {
                    "Срок" => item.Closing.KeepAge,
                    "Серия" => rule?.KeepSeries ?? true,
                    "Контроль" => rule?.KeepControl,
                    _ => null,
                };
                if (test.Variant == Filters[2])
                {
                    evidence.Add(FormattableString.Invariant($"#{a.Id} · {a.Time} · цена {item.Price} · исход {item.Reaction?.ToString() ?? "нет пары"} · {keep?.ToString() ?? "нет истории контроля, сохранить"}"));
                }
                if (keep.HasValue && a.Missing == null && a.Slice.Market != "?")
                {
                    result.Add(a.Id, Filter(a.Id, keep.Value, a.Answer == true,
                        FormattableString.Invariant($"{test.Variant} · {a.Time} · n={rule?.Prior ?? 0}, пар {rule?.Matched ?? 0}")));
                }
            }
            return result;
        }
    }

    // Перебор только по свече и доступным версиям зон. Контакты и реакции сюда не передаются.
    internal static Dictionary<int, List<Outside>> CloseLog(Scale scale, long[] cuts, InferenceOptions settings, CancellationToken token)
    {
        var result = scale.Zones.Where(z => z.Rule == "exact").ToDictionary(z => z.Version, _ => new List<Outside>());
        if (result.Count == 0)
        {
            return result;
        }
        var changes = scale.Zones.Select(z => z.Known).Concat(scale.Zones.Where(z => z.Until != null).Select(z => z.Until!.Value))
            .Distinct().Order().ToArray();
        var cursor = 0;
        var active = Array.Empty<Zone>();
        var levels = Array.Empty<Zone>();
        var upper = Array.Empty<decimal>();
        bool Contains(decimal price)
        {
            var left = 0;
            var right = active.Length;
            while (left < right)
            {
                var mid = (left + right) / 2;
                if (active[mid].Lower <= price)
                {
                    left = mid + 1;
                }
                else
                {
                    right = mid;
                }
            }
            return left > 0 && upper[left - 1] >= price;
        }

        Func<decimal, bool> contains = Contains;
        for (var i = 0; i < scale.Samples.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var bar = scale.Samples[i].Bar;
            var part = Array.FindLastIndex(cuts, time => bar.Closed >= time);
            if (bar.Known > bar.Closed || part is < 0 or > 4)
            {
                continue;
            }
            if (cursor < changes.Length && changes[cursor] <= bar.Closed)
            {
                while (cursor < changes.Length && changes[cursor] <= bar.Closed)
                {
                    cursor++;
                }
                active = scale.Zones.Where(z => z.Known <= bar.Closed && !(z.Until <= bar.Closed)).OrderBy(z => z.Lower).ToArray();
                levels = active.Where(z => z.Rule == "exact").ToArray();
                upper = new decimal[active.Length];
                for (var j = 0; j < upper.Length; j++)
                {
                    upper[j] = j == 0 ? active[j].Upper : Math.Max(upper[j - 1], active[j].Upper);
                }
            }
            foreach (var zone in levels)
            {
                if (bar.Close >= zone.Lower && bar.Close <= zone.Upper)
                {
                    continue;
                }
                var above = bar.Close > zone.Upper;
                var keep = (bar.Closed - zone.Since) / scale.Interval < settings.AgeBars;
                var offset = ControlOffset(zone, bar.Close, bar.Closed, settings, contains);
                var runs = result[zone.Version];
                var prior = runs.Count == 0 ? default : runs[^1];
                if (runs.Count != 0 && prior.Last == i - 1 && prior.Above == above &&
                    prior.Part == part && prior.KeepAge == keep && prior.Offset == offset)
                {
                    runs[^1] = prior with { Last = i };
                }
                else
                {
                    runs.Add(new(i, i, part, above, keep, offset));
                }
            }
        }
        return result;
    }

    internal static Observation Filter(int id, bool keep, bool useful, string basis) =>
        new(id, 1, keep ? 1 : 0, useful ? 0 : 1, keep == useful ? 0 : 1, basis,
            !keep && useful ? -1 : 0, !keep && !useful ? 1 : 0);

    internal static decimal? SelectControl(Zone zone, Zone[] zones, decimal close, long known, InferenceOptions settings)
    {
        var offset = ControlOffset(zone, close, known, settings, p =>
            zones.Any(z => z.Known <= known && !(z.Until <= known) && z.Lower <= p && p <= z.Upper));
        return offset == 0 ? null : zone.Lower + offset * close * settings.ControlDistance;
    }

    private static int ControlOffset(Zone zone, decimal close, long known, InferenceOptions settings, Func<decimal, bool> contains)
    {
        var sign = (settings.Seed ^ zone.Version ^ known) % 2 == 0 ? 1 : -1;
        for (var i = 0; i < 2; i++)
        {
            var direction = i == 0 ? sign : -sign;
            var candidate = zone.Lower + direction * close * settings.ControlDistance;
            if (candidate > 0 && (candidate - close) * (zone.Lower - close) > 0 && !contains(candidate))
            {
                return direction;
            }
        }
        return 0;
    }
}
