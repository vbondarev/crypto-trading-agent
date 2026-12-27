namespace Simulator.Application.Studies;

internal static partial class PriceStructure
{
    internal sealed record Zone(int Version, string Rule, bool Top, decimal Lower, decimal Upper,
        long Since, long Known, long? Until, long[] Members, decimal? Distance, int Bounces);
    internal sealed record Touch(int Version, long Time, long Known, long Age, int Prior, bool Above,
        bool Gap, bool Ambiguous, long? Returned, int[] Impulses);

    internal sealed class Levels
    {
        private readonly List<Zone> versions = [];
        private readonly List<Touch> touches = [];
        private readonly Dictionary<int, int> pending = [];
        private readonly List<Series> series = [];
        private readonly List<Pivot>[] pivots = [[], []];

        private sealed record Series(string Rule, decimal? Tolerance, bool Relative, bool Top)
        {
            internal List<int> Active { get; set; } = [];
        }

        internal Levels(StructureOptions options)
        {
            foreach (var top in new[] { true, false })
            {
                series.Add(new("exact", null, false, top));
                series.AddRange(options.PercentZones.Select((x, i) => new Series($"p{i}", x, true, top)));
                series.AddRange(options.AtrZones.Select((x, i) => new Series($"a{i}", x, false, top)));
            }
        }

        internal void Reset(long end)
        {
            foreach (var set in series)
            {
                foreach (var index in set.Active)
                {
                    versions[index] = versions[index] with { Until = end };
                }
                set.Active.Clear();
            }
            pending.Clear();
            foreach (var list in pivots)
            {
                list.Clear();
            }
        }

        internal void Add(Pivot point, decimal? atr)
        {
            var sorted = pivots[point.Top ? 1 : 0];
            var position = sorted.FindIndex(p => p.Price > point.Price);
            sorted.Insert(position < 0 ? sorted.Count : position, point);
            foreach (var set in series.Where(s => s.Top == point.Top))
            {
                if (set.Tolerance == null)
                {
                    set.Active.Add(Create(set, point.Known, [point], null));
                    continue;
                }
                var existing = set.Active.ToDictionary(i => versions[i].Members[0]);
                var updated = new List<int>();
                for (var i = 0; i < sorted.Count && (set.Relative || atr is > 0);)
                {
                    var first = sorted[i];
                    var limit = set.Relative ? first.Price * set.Tolerance.Value / 100 : atr!.Value * set.Tolerance.Value;
                    var j = i + 1;
                    while (j < sorted.Count && sorted[j].Price - first.Price <= limit)
                    {
                        j++;
                    }
                    var members = sorted.GetRange(i, j - i);
                    if (existing.TryGetValue(first.Time, out var index) &&
                        versions[index].Members.SequenceEqual(members.Select(p => p.Time)))
                    {
                        updated.Add(index);
                        existing.Remove(first.Time);
                    }
                    else
                    {
                        updated.Add(Create(set, point.Known, members, limit));
                    }
                    i = j;
                }
                foreach (var old in existing.Values)
                {
                    versions[old] = versions[old] with { Until = point.Known };
                }
                set.Active = updated;
            }
        }

        private int Create(Series set, long known, List<Pivot> members, decimal? distance)
        {
            var index = versions.Count;
            versions.Add(new(index, set.Rule, set.Top, members[0].Price, members[^1].Price,
                members.Min(p => p.Known), known, null, members.Select(p => p.Time).ToArray(), distance, 0));
            return index;
        }

        internal void Observe(Bar bar, decimal previous, decimal open, CancellationToken token)
        {
            // Начатый контакт сохраняет исходные границы даже при смене состава зоны.
            var continuing = pending.Keys.ToHashSet();
            foreach (var id in continuing)
            {
                Resolve(id, bar);
            }
            foreach (var set in series)
            {
                token.ThrowIfCancellationRequested();
                foreach (var id in set.Active)
                {
                    var z = versions[id];
                    var above = previous > z.Upper;
                    if ((!above && previous >= z.Lower) || continuing.Contains(id) || bar.Time < z.Known)
                    {
                        continue;
                    }
                    var gap = above ? open < z.Lower : open > z.Upper;
                    if (!gap && (bar.Low > z.Upper || bar.High < z.Lower))
                    {
                        continue;
                    }
                    var ambiguous = bar.High > z.Upper && bar.Low < z.Lower;
                    touches.Add(new(id, bar.Time, bar.Known, bar.Time - z.Since, z.Bounces,
                        above, gap, ambiguous, null, []));
                    if (!gap)
                    {
                        pending[id] = touches.Count - 1;
                        if (!ambiguous || (above ? bar.Close < z.Lower : bar.Close > z.Upper))
                        {
                            Resolve(id, bar);
                        }
                    }
                }
            }
        }

        private void Resolve(int id, Bar bar)
        {
            var z = versions[id];
            if (bar.Close >= z.Lower && bar.Close <= z.Upper)
            {
                return;
            }
            var index = pending[id];
            var touch = touches[index];
            if (touch.Above == (bar.Close > z.Upper))
            {
                versions[id] = z with { Bounces = z.Bounces + 1 };
                touches[index] = touch with { Returned = bar.Known };
            }
            pending.Remove(id);
        }

        internal Zone[] History(long start)
        {
            var referenced = touches.Where(t => t.Known >= start).Select(t => t.Version).ToHashSet();
            return versions.Where(v => v.Until == null || v.Until > start || referenced.Contains(v.Version)).ToArray();
        }

        internal Touch[] Contacts(long start, List<Leg> legs)
        {
            var active = new List<Leg>();
            var ordered = legs.OrderBy(l => l.Start).ToArray();
            var index = 0;
            var result = new List<Touch>();
            foreach (var t in touches.Where(t => t.Known >= start))
            {
                while (index < ordered.Length && ordered[index].Start <= t.Time)
                {
                    active.Add(ordered[index++]);
                }
                active.RemoveAll(l => l.End <= t.Time);
                result.Add(t with { Impulses = active.Select(l => l.Id).ToArray() });
            }
            return [.. result];
        }
    }
}
