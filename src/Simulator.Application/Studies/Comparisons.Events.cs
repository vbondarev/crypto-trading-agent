using Simulator.Application.Storage.CandleHistory;
using static Simulator.Application.Studies.ComparisonFeatures;
using static Simulator.Application.Studies.PriceStructure;

namespace Simulator.Application.Studies;

internal static partial class Comparisons
{
    internal sealed record Slice(string Scale, string Kind, bool Up, int H, decimal Parameter, string Market);
    internal sealed record Anchor(int Id, Slice Slice, int Source, int Sample, long Time, long Decision,
        long End, long? Known, bool? Answer, string? Missing, string? Root, Dictionary<string, int> Legs)
    {
        public long EventKnown { get; init; } = Decision;
    }
    private static readonly string[] RequiredTracks = ["basic", "atr", .. StructureOptions.TurnGrid.Select((_, i) => "r" + i)];
    internal sealed record History(int Version, int Prior);
    internal sealed record Feature(int Sample, long Known, Values Indicators, int?[][] Trends, History[] Zones,
        string? Phase, bool Confirmation, decimal? Excess)
    {
        public decimal?[] ExtraRsi { get; init; } = [];
    }
    internal sealed record Inventory(Alternative[] Windows, Dictionary<string, int> ZoneOnly,
        Dictionary<string, long[]> Durations, Feature[] Features);

    internal sealed record Input(List<Bar> Bars, Dictionary<string, Dictionary<long, (long Known, int State)>> Markets);
    internal sealed record Trial(Anchor Anchor, string Family, string Variant, string Context,
        decimal? Base, decimal? Value, string? Missing, bool Numeric = false, bool Logistic = false);

    internal sealed record Start(string Kind, long Time, long Origin, bool Up, decimal Size, int Horizon);

    internal static HashSet<Start> Starts(Scale scale, Outcomes.Result results)
    {
        var zones = scale.Zones.ToDictionary(z => z.Version);
        var starts = new HashSet<Start>();
        foreach (var depth in results.Depths)
        {
            var pivot = scale.Points[depth.Pivot];
            starts.Add(new("depth", scale.Samples[depth.Recovery.Start].Bar.Time, pivot.Time, pivot.Top, depth.Threshold, 0));
        }
        foreach (var bounce in results.Bounces)
        {
            var contact = scale.Contacts[bounce.Contact];
            var zone = zones[contact.Version];
            if (zone.Rule == "exact")
            {
                starts.Add(new("bounce", contact.Time, zone.Members[0], contact.Above, bounce.B, bounce.H));
            }
        }
        foreach (var exit in results.Exits.Where(e => !e.Wick && zones[e.Edge].Rule == "exact"))
        {
            starts.Add(new("exit", scale.Samples[exit.Start].Bar.Time, zones[exit.Edge].Members[0], exit.Up, 0, 0));
        }
        return starts;
    }

    internal static Inventory Collect(string symbol, Scale scale, Outcomes.Result events, Input input,
        StructureOptions options, long start, long end, Outcomes.Delisting? termination, List<Anchor> anchors, List<Trial> trials,
        CancellationToken token)
    {
        var bars = input.Bars;
        var offset = bars.Count - scale.Samples.Length;
        var indicators = Indicators(bars, options.Comparison.RegimeBars, token);
        var alternatives = new List<Alternative>();
        var original = Starts(scale, events);
        var trends = Widths.Select(w =>
        {
            var rows = Trends(bars, w, scale, out var summary, token);
            if (w == options.Window)
            {
                alternatives.Add(summary with { OwnStarts = original.Count });
                return rows;
            }
            var settings = options.WithWidth(w);
            var candles = bars.Select(b => new Minute(symbol, b.Time, b.Closed, b.Known, b.Open, b.High,
                b.Low, b.Close, b.Volume, "pinned"));
            var other = Calculate(scale.Name, candles, start, end, settings, 0, token);
            var own = Starts(other, Outcomes.Evaluate(other, settings, termination, token));
            var count = own.Count;
            own.SymmetricExceptWith(original);
            alternatives.Add(summary with { OwnStarts = count, DifferentStarts = own.Count });
            return rows;
        }).ToArray();
        var zones = scale.Zones.ToDictionary(z => z.Version);
        var closed = scale.Contacts.Where(t => t.Returned != null).GroupBy(t => t.Version)
            .ToDictionary(g => g.Key, g => g.OrderBy(t => t.Returned).ToArray());
        var byMember = scale.Zones.SelectMany(z => z.Members.Select(m => (m, z))).ToLookup(p => (p.m, p.z.Top));
        var exact = scale.Contacts.Where(t => !t.Gap && zones[t.Version].Rule == "exact")
            .Select(t => (t.Time, zones[t.Version].Top, zones[t.Version].Members[0])).ToHashSet();
        var added = scale.Contacts.Where(t => !t.Gap && zones[t.Version].Rule != "exact" &&
                !zones[t.Version].Members.Any(m => exact.Contains((t.Time, zones[t.Version].Top, m))))
            .GroupBy(t => zones[t.Version].Rule).ToDictionary(g => g.Key, g => g.Count());
        var history = new List<Feature>();
        var tracks = scale.Legs.GroupBy(l => l.Rule).ToDictionary(g => g.Key, g => g.ToArray());

        void Add(string kind, int source, int index, int h, decimal parameter, bool up, bool? answer,
            int? pivot = null, Outcomes.Exit? exit = null, Touch? contact = null)
        {
            token.ThrowIfCancellationRequested();
            var row = bars[index + offset];
            if (row.Time < start)
            {
                return;
            }

            var decision = contact == null ? row.Known : row.Time;
            var at = index + offset - (contact == null ? 0 : 1);
            var stop = row.Closed + h * scale.Interval;
            var full = h < scale.Samples.Length - index && scale.Samples[index + h].Bar.Closed == stop &&
                stop < end && !(termination?.Time < stop);
            var missing = !full ? "Неполный горизонт" : answer == null ? "Неизвестный исход" :
                contact == null && decision > row.Closed ? "Исход начался до публикации" :
                at < 0 || bars[at].Known > decision || (contact != null && bars[at].Closed != decision)
                    ? "Нет известной свечи" : null;
            var k = Math.Max(0, at);
            var b = bars[k];
            var market = new List<string>();
            foreach (var (name, states) in input.Markets)
            {
                if (states.TryGetValue(b.Time, out var state) && state.Known <= decision)
                {
                    market.Add(name + "=" + state.State);
                }
            }
            var regime = market.Count == input.Markets.Count && market.Count > 0 ? string.Join("/", market) : "?";
            var slice = new Slice(scale.Name, kind, up, h, parameter, regime);
            var onConfirmation = pivot is int p && scale.Points[p].Known == decision;
            var legs = new Dictionary<string, int>();
            var directions = new Dictionary<string, int>();
            foreach (var (rule, track) in tracks)
            {
                var previous = Array.FindLastIndex(track, l => l.Start <= row.Time);
                if (previous >= 0 && row.Time < track[previous].End)
                {
                    legs[rule] = track[previous].Id;
                }
                var j = Array.FindLastIndex(track, l => l.Start <= decision);
                if (j >= 0 && decision < track[j].End)
                {
                    directions[rule] = track[j].Direction;
                }
            }
            var anchor = new Anchor(anchors.Count, slice, source, index, row.Time, decision, stop,
                full ? scale.Samples[index + h].Bar.Known : null, answer, missing,
                pivot == null ? null : scale.Name + "/" + pivot, legs) { EventKnown = row.Known };
            anchors.Add(anchor);
            var val = indicators[k];
            var profiles = trends.Select(t => t[k]).ToArray();
            var basic = profiles[Array.IndexOf(Widths, options.Window)][0];
            var context = basic?.ToString() ?? "?";
            var matches = new List<History>();
            void Compare(string family, string variant, decimal? baseline, decimal? value,
                string control = "", bool numeric = false, bool logistic = false, string? reason = null)
            {
                var absent = missing ?? (regime == "?" ? "Режим рынка неизвестен" :
                    control.Contains('?') ? "Нет сопоставимого контекста" :
                    baseline == null || value == null ? reason ?? "Нет признака или прогрева" : null);
                trials.Add(new(anchor, family, variant, control, baseline, value, absent, numeric, logistic));
            }
            for (var w = 0; w < Widths.Length; w++)
            {
                var profile = profiles[w];
                if (w != 1)
                {
                    Compare("Окно", Widths[w].ToString(), profiles[1][0], profile[0]);
                }

                for (var m = 0; m < Factors.Length; m++)
                {
                    Compare("Фильтр " + Widths[w], FormattableString.Invariant($"{Factors[m]}"), profile[0], profile[m + 1]);
                }
            }
            if (contact != null)
            {
                var level = zones[contact.Version];
                foreach (var rule in options.PercentZones.Select((_, i) => "p" + i).Concat(options.AtrZones.Select((_, i) => "a" + i)))
                {
                    var found = byMember[(level.Members[0], level.Top)].Select(p => p.z)
                        .FirstOrDefault(z => z.Rule == rule && z.Known <= decision && (z.Until == null || z.Until > decision));
                    int? count = null;
                    if (found != null)
                    {
                        var returns = closed.GetValueOrDefault(found.Version) ?? [];
                        count = returns.LastOrDefault(t => t.Returned <= decision && t.Time < decision)?.Prior + 1 ??
                            scale.Contacts.FirstOrDefault(t => t.Version == found.Version)?.Prior ?? found.Bounces;
                        matches.Add(new(found.Version, count.Value));
                    }
                    Compare("Зона", rule, Math.Min(2, contact.Prior), count.HasValue ? Math.Min(2, count.Value) : null, context);
                }
            }
            if (scale.Name is "H1" or "M15")
            {
                foreach (var (v, i) in options.Reversals.Select((v, i) => (v, i)))
                {
                    var direction = directions.TryGetValue("r" + i, out var sign) ? sign : (int?)null;
                    Compare(Turn, FormattableString.Invariant($"{v}"), 0, direction, context);
                }
            }
            void Measure(string name, decimal? value, bool numeric = true, string extra = "", string? reason = null) =>
                Compare(name, name, 0, value, context + "/" + extra, numeric, reason: reason);
            Measure("EMA20", val.Fast);
            Measure("EMA50", val.Slow);
            Measure("Наклон 20", val.FastSlope);
            Measure("Наклон 50", val.SlowSlope);
            Measure("Порядок EMA", val.Order, false);
            var timing = onConfirmation ? "pivot" : "later";
            Measure("RSI", val.Rsi, true, timing);
            Measure("Знак RSI", val.RsiSign, false, timing + "/" + (val.PriceSign?.ToString() ?? "?"));
            Measure("Предыдущее изменение RSI", val.PriorRsiChange, true, timing);
            Measure("ATR %", val.Relative);
            Measure("Изменение ATR", val.Change);
            Compare("Режим ATR", "Режим ATR", val.Relative, val.Regime, context, logistic: true);
            if (exit != null)
            {
                Compare("Шкала движения", "ATR", exit.Percent, exit.Units, context, numeric: true);
            }

            if (pivot != null)
            {
                var d = events.Depths[source];
                Compare("Шкала движения", "ATR", d.Percent, d.Units, context, numeric: true);
            }
            string? Phase(Bar candle)
            {
                var periods = options.Comparison.Schedule.Where(f => f.Symbol == symbol && f.From <= candle.Closed &&
                    f.Until > candle.Closed && f.Known <= candle.Closed && f.Minutes > 0 && !string.IsNullOrWhiteSpace(f.Source)).ToArray();
                if (periods.Length != 1)
                {
                    return null;
                }

                var f = periods[0];
                return (candle.Time / 3600000 % 168) + "/" + f.Minutes + "/" + ((candle.Closed - f.From) / 60000 % f.Minutes);
            }
            var phase = Phase(b);
            Measure("Объём", val.Volume, true, phase ?? "?");
            if (exit != null)
            {
                Measure("Объём до пробоя", k > 0 && bars[k - 1].Closed == b.Time && bars[k - 1].Known <= b.Time
                    ? indicators[k - 1].Volume : null, true, k > 0 ? Phase(bars[k - 1]) ?? "?" : "?");
            }

            history.Add(new(at - offset, b.Known, val, profiles, [.. matches], phase, onConfirmation, exit?.Percent)
            {
                ExtraRsi = HypothesisPairs.RsiValues(options.Inference, scale, bars, indicators, k, decision),
            });
        }

        for (var i = 0; i < events.Depths.Length; i++)
        {
            var d = events.Depths[i];
            foreach (var h in options.Horizons)
            {
                Add("depth", i, d.Recovery.Start, h, d.Threshold, scale.Points[d.Pivot].Top, d.Recovery.By(h), d.Pivot);
            }
        }
        for (var i = 0; i < events.Exits.Length; i++)
        {
            var x = events.Exits[i];
            if (x.Wick || zones[x.Edge].Rule != "exact")
            {
                continue;
            }

            foreach (var path in x.Paths)
            {
                foreach (var target in path.Targets)
                {
                    Add("exit", i, x.Start, path.H, target.A, x.Up, target.Reached, exit: x);
                }
            }
        }
        for (var i = 0; i < events.Bounces.Length; i++)
        {
            var bounce = events.Bounces[i];
            var t = scale.Contacts[bounce.Contact];
            if (zones[t.Version].Rule == "exact")
            {
                Add("bounce", i, bounce.Start, bounce.H, bounce.B, t.Above, bounce.Reaction, contact: t);
            }
        }
        return new([.. alternatives], added, tracks.ToDictionary(t => t.Key, t => t.Value.Select(l => l.End - l.Start).ToArray()), [.. history]);
    }
}
