using static Simulator.Application.Studies.PriceStructure;

namespace Simulator.Application.Studies;

internal static partial class Outcomes
{
    internal sealed record Exit(int Start, int Edge, int? Opposite, bool Up, bool Wick, bool Both,
        int? Contact, decimal? Atr, decimal Excess, decimal? Percent, decimal? Units,
        Watch? Return, int? Jump, int? Shadow, int? Touch, decimal? Depth, int Inside, int? Retest, Path[] Paths);
    internal sealed record Path(int H, int Last, bool? Returned, decimal? Removal, decimal? Extra,
        decimal? FullExtra, Target[] Targets);
    internal sealed record Target(decimal A, bool? Already, bool? Reached, int? First);

    internal sealed partial class Series
    {
        internal IEnumerable<Exit> Breakouts(StructureOptions options)
        {
            var contacts = scale.Contacts.Select((x, i) => (x, i)).ToDictionary(t => (t.x.Version, t.x.Time), t => t.i);
            foreach (var family in scale.Zones.GroupBy(z => z.Rule))
            {
                var ordered = family.OrderBy(z => z.Known).ToArray();
                var active = new List<Zone>();
                var blocked = new Dictionary<int, Zone>();
                var pending = new Dictionary<int, Zone?>();
                var cursor = 0;
                var wicks = new HashSet<(int, int)>();
                for (var i = 1; i < Bars.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    wicks.Clear();
                    var bar = Bars[i];
                    var previous = Bars[i - 1];
                    if (!Next(i) || previous.Known >= bar.Closed)
                    {
                        pending.Clear();
                        blocked.Clear();
                        continue;
                    }
                    // Only expiry of the tested edge ends its approach. Its opposite
                    // remains frozen even if that zone has since been replaced.
                    var changed = active.RemoveAll(z =>
                    {
                        if (z.Until == null || z.Until > bar.Time)
                        {
                            return false;
                        }
                        pending.Remove(z.Version);
                        blocked.Remove(z.Version);
                        return true;
                    }) > 0;
                    while (cursor < ordered.Length && ordered[cursor].Known <= bar.Time)
                    {
                        var z = ordered[cursor++];
                        if (z.Until == null || z.Until > bar.Time)
                        {
                            active.Add(z);
                            changed = true;
                        }
                    }
                    if (changed)
                    {
                        active.Sort((x, y) => x.Lower.CompareTo(y.Lower));
                    }
                    var lower = active.LastOrDefault(z => !z.Top && z.Upper < previous.Close);
                    var upper = active.FirstOrDefault(z => z.Top && z.Lower > previous.Close);
                    foreach (var edge in active)
                    {
                        var up = edge.Top;
                        if (blocked.TryGetValue(edge.Version, out var original))
                        {
                            if (!Inside(previous.Close, edge, original))
                            {
                                continue;
                            }
                            blocked.Remove(edge.Version);
                        }
                        var opposite = up ? lower : upper;
                        if (up ? previous.Close < edge.Lower : previous.Close > edge.Upper)
                        {
                            pending[edge.Version] = opposite;
                        }
                        if (!pending.TryGetValue(edge.Version, out var other))
                        {
                            continue;
                        }
                        var far = up ? edge.Upper : edge.Lower;
                        var both = other != null && (up ? bar.Low < other.Lower : bar.High > other.Upper);
                        var broken = up ? bar.Close > far : bar.Close < far;
                        var wick = (up ? bar.High > far : bar.Low < far) && Inside(bar.Close, edge, other);
                        if (!broken && !wick)
                        {
                            if (other != null && (up ? bar.Close <= other.Upper : bar.Close >= other.Lower))
                            {
                                pending.Remove(edge.Version);
                            }
                            continue;
                        }
                        pending.Remove(edge.Version);
                        if (wick && both && other != null && !wicks.Add((Math.Min(edge.Version, other.Version), Math.Max(edge.Version, other.Version))))
                        {
                            continue;
                        }
                        if (broken && other != null)
                        {
                            blocked[edge.Version] = other;
                        }
                        int? contact = contacts.TryGetValue((edge.Version, bar.Time), out var id) ? id : null;
                        yield return Trace(i, edge, other, wick, both, contact, options);
                    }
                }
            }
        }

        private static bool Inside(decimal price, Zone edge, Zone? opposite) => opposite != null &&
            (edge.Top ? price < edge.Lower && price > opposite.Upper : price > edge.Upper && price < opposite.Lower);

        internal Exit Trace(int i, Zone edge, Zone? other, bool wick, bool both, int? contact, StructureOptions options)
        {
            var up = edge.Top;
            var sign = up ? 1 : -1;
            var far = up ? edge.Upper : edge.Lower;
            var near = up ? edge.Lower : edge.Upper;
            var close = Bars[i].Close;
            var atr = PriorAtr(i);
            var excess = wick ? 0 : sign * (close - far);
            var paths = new List<Path>();
            int? hit = null;
            int? jump = null;
            int? shadow = null;
            int? touch = null;
            int? retest = null;
            decimal? depth = null;
            var inside = 0;
            var last = i;
            if (!wick && other != null)
            {
                while (Next(last + 1))
                {
                    token.ThrowIfCancellationRequested();
                    var bar = Bars[++last];
                    if (bar.High >= edge.Lower && bar.Low <= edge.Upper)
                    {
                        touch ??= last;
                    }
                    if (Inside(bar.Close, edge, other))
                    {
                        hit = last;
                        depth = sign * (near - bar.Close);
                        break;
                    }
                    if (up ? bar.Close < other.Lower : bar.Close > other.Upper)
                    {
                        jump ??= last;
                    }
                    if (up ? bar.Low < near : bar.High > near)
                    {
                        shadow ??= last;
                    }
                }
                if (hit is int first)
                {
                    for (var j = first; Next(j); j++)
                    {
                        token.ThrowIfCancellationRequested();
                        var bar = Bars[j];
                        if (j > first && bar.High >= edge.Lower && bar.Low <= edge.Upper)
                        {
                            retest ??= j;
                        }
                        if (j == first + inside && Inside(bar.Close, edge, other))
                        {
                            inside++;
                            depth = Math.Max(depth!.Value, sign * (near - bar.Close));
                        }
                        else if (retest != null)
                        {
                            break;
                        }
                    }
                }
                foreach (var h in options.Horizons)
                {
                    decimal? full = null;
                    decimal? removal = null;
                    decimal? extra = null;
                    var through = i;
                    var reached = new int?[options.Continuations.Length];
                    while (through - i < h && Next(through + 1))
                    {
                        var bar = Bars[++through];
                        var move = sign * ((up ? bar.High : bar.Low) - close);
                        full = Math.Max(full ?? 0, move);
                        if (through <= last)
                        {
                            extra = full;
                            removal = Math.Max(removal ?? 0, move + excess);
                            for (var k = 0; k < reached.Length; k++)
                            {
                                if (move >= options.Continuations[k] * atr)
                                {
                                    reached[k] ??= through;
                                }
                            }
                        }
                    }
                    var returned = Finish(i, last, hit).By(h);
                    var targets = options.Continuations.Select((a, k) => new Target(a, atr == null ? null : excess >= a * atr,
                        reached[k] != null ? true : atr == null || returned == null || extra == null ? null : false, reached[k])).ToArray();
                    paths.Add(new(h, through, returned, removal, extra, full, targets));
                }
            }
            return new(i, edge.Version, other?.Version, up, wick, both, contact, atr, excess,
                far > 0 ? 100 * excess / far : null, excess / atr,
                wick || other == null ? null : Finish(i, last, hit), jump, shadow, touch, depth, inside, retest, [.. paths]);
        }
    }
}
