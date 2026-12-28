using static Simulator.Application.Studies.Comparisons;
using static Simulator.Application.Studies.HypothesisCatalog;
using static Simulator.Application.Studies.PriceStructure;

namespace Simulator.Application.Studies;

internal static partial class HypothesisPairs
{
    internal sealed partial class Population
    {
        private Dictionary<int, Observation> Controls(List<Anchor> rows, Test test, List<string> evidence)
        {
            var scale = scales[test.Slice.Scale];
            var outcomes = episodes.Scales[scale.Name].Bounces;
            var zones = scale.Zones.ToDictionary(z => z.Version);
            var series = new Outcomes.Series(scale, episodes.Delisting, token);
            var result = new Dictionary<int, Observation>();
            Touch TouchOf(Anchor a) => scale.Contacts[outcomes[a.Source].Contact];

            foreach (var level in rows.GroupBy(a => TouchOf(a).Version))
            {
                var zone = zones[level.Key];
                var history = new List<(Anchor A, bool? Control)>();
                // Решения привязаны к закрытию, включая дни без подхода. Храним только
                // изменения правила и последнюю применённую запись с ценой контроля.
                var cursor = Array.FindIndex(scale.Samples, s => s.Bar.Closed >= zone.Known);
                if (cursor < 0)
                {
                    continue;
                }
                (bool? Keep, int History, int Controls)? priorDecision = null;
                Bar? last = null;
                decimal? price = null;
                foreach (var a in level.OrderBy(a => a.Time))
                {
                    token.ThrowIfCancellationRequested();
                    var touch = TouchOf(a);
                    while (cursor < a.Sample)
                    {
                        var bar = scale.Samples[cursor++].Bar;
                        if (bar.Known > bar.Closed || bar.Close >= zone.Lower && bar.Close <= zone.Upper ||
                            bar.Closed >= zone.Until || bar.Close > zone.Upper != test.Slice.Up)
                        {
                            continue;
                        }
                        var part = Array.FindLastIndex(Cuts, t => bar.Closed >= t);
                        if (part is < 0 or > 4)
                        {
                            continue;
                        }
                        // Ретроспективная связь меняет допуск, но не решение в прошлом.
                        var prior = history.Where(h => h.A.Known < bar.Closed && part > 0 &&
                            frames[part - 1].Training(h.A.Id)).ToArray();
                        var matched = prior.Where(h => h.Control.HasValue).ToArray();
                        bool? keep = test.Variant switch
                        {
                            "Срок" => (bar.Closed - zone.Since) / scale.Interval < settings.AgeBars,
                            "Серия" => prior.Length < settings.Misses || prior.TakeLast(settings.Misses).Any(h => h.A.Answer == true),
                            "Контроль" when matched.Length >= Math.Max(1, policy.MinHistory) =>
                                matched.Average(h => (h.A.Answer == true ? 1m : 0) - (h.Control == true ? 1m : 0)) >= settings.ControlMargin,
                            _ => null,
                        };
                        var state = (keep, prior.Length, matched.Length);
                        if (priorDecision != state)
                        {
                            evidence.Add(FormattableString.Invariant($"V{zone.Version} · с {bar.Closed} · {keep?.ToString() ?? "нет контроля, сохранить"} · n={prior.Length}, пар {matched.Length}"));
                            priorDecision = state;
                        }
                        last = bar;
                        price = test.Variant == Filters[2] ? SelectControl(zone, scale.Zones, bar.Close, bar.Closed, settings) : null;
                    }
                    if (last == null || last.Closed != a.Time || a.Slice.Market == "?" || a.Missing != null)
                    {
                        continue;
                    }
                    bool? control = null;
                    if (test.Variant == Filters[2])
                    {
                        var current = scale.Samples[a.Sample].Bar;
                        if (price is decimal p && current.Low <= p && current.High >= p)
                        {
                            control = series.Test(-1, a.Sample, a.Slice.H, a.Slice.Parameter, null,
                                zone with { Lower = p, Upper = p }, touch.Above).Reaction;
                        }
                        evidence.Add(FormattableString.Invariant($"#{a.Id} · {last.Closed} · цена {price} · исход {control?.ToString() ?? "нет пары"}"));
                    }
                    if (priorDecision is { Keep: { } decision } info)
                    {
                        result.Add(a.Id, Filter(a.Id, decision, a.Answer == true,
                            FormattableString.Invariant($"{test.Variant} · {last.Closed} · n={info.History}, пар {info.Controls}")));
                    }
                    history.Add((a, control));
                }
            }
            return result;
        }
    }

    internal static Observation Filter(int id, bool keep, bool useful, string basis) =>
        new(id, 1, keep ? 1 : 0, useful ? 0 : 1, keep == useful ? 0 : 1, basis,
            !keep && useful ? -1 : 0, !keep && !useful ? 1 : 0);

    // Обе цены определены на одном закрытии. Отсутствие касания не превращается в отрицательный исход.
    internal static decimal? SelectControl(Zone zone, Zone[] zones, decimal close, long known, InferenceOptions settings)
    {
        var sign = (settings.Seed ^ zone.Version ^ known) % 2 == 0 ? 1 : -1;
        foreach (var direction in new[] { sign, -sign })
        {
            var candidate = zone.Lower + direction * close * settings.ControlDistance;
            if (candidate > 0 && (candidate - close) * (zone.Lower - close) > 0 &&
                !zones.Any(z => z.Known <= known && !(z.Until <= known) && z.Lower <= candidate && candidate <= z.Upper))
            {
                return candidate;
            }
        }
        return null;
    }
}
