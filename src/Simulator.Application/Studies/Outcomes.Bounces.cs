using static Simulator.Application.Studies.PriceStructure;

namespace Simulator.Application.Studies;

internal static partial class Outcomes
{
    internal sealed record Signal(int Index, decimal Price, long Known, bool? Clean, decimal? Before,
        int Through, decimal? Favorable, decimal? Adverse, bool? Continued, decimal? Goal)
    {
        public decimal? Percent => Price > 0 ? 100 * Favorable / Price : null;
    }
    internal sealed record Attempt(Signal? Signal, string? Classification, string? Reason = null);
    internal sealed record Bounce(int Contact, int Start, int H, int Last, decimal B, decimal? Atr,
        decimal? Target, int? Hit, bool? Reaction, long? SinceReturn, string Stop, Attempt[] Methods);

    internal sealed partial class Series
    {
        internal IEnumerable<Bounce> Bounces(StructureOptions options)
        {
            var zones = scale.Zones.ToDictionary(z => z.Version);
            var prior = new Dictionary<int, long>();
            var locked = new Dictionary<(string, bool, long, int), long>();
            for (var c = 0; c < scale.Contacts.Length; c++)
            {
                token.ThrowIfCancellationRequested();
                var contact = scale.Contacts[c];
                if (contact.Gap || !Index.TryGetValue(contact.Time, out var i) || !Next(i))
                {
                    continue;
                }
                var z = zones[contact.Version];
                var since = prior.TryGetValue(z.Version, out var t) && t <= contact.Time ? contact.Time - t : (long?)null;
                if (contact.Returned is { } returned)
                {
                    prior[z.Version] = returned;
                }
                foreach (var h in options.Horizons)
                {
                    if (z.Members.Any(m => locked.TryGetValue((z.Rule, z.Top, m, h), out var end) && end >= contact.Time))
                    {
                        continue;
                    }
                    foreach (var member in z.Members)
                    {
                        locked[(z.Rule, z.Top, member, h)] = contact.Time + h * scale.Interval;
                    }
                    foreach (var b in options.BounceDistances)
                    {
                        yield return Test(c, i, h, b, since, z, contact.Above);
                    }
                }
            }
        }

        internal Bounce Test(int c, int i, int h, decimal b, long? since, Zone z, bool above)
        {
            var sign = above ? 1 : -1;
            var edge = above ? z.Upper : z.Lower;
            var far = above ? z.Lower : z.Upper;
            var atr = PriorAtr(i);
            var distance = b * atr;
            var target = edge + sign * distance;
            var signals = new Signal?[3];
            var uncertain = new bool[3];
            var last = i;
            int? hit = null;
            var possible = false;
            var outside = false;
            var pierced = false;
            var stopped = false;
            var run = 0;
            var before = 0m;
            for (var j = i; j - i <= h && Next(j); j++)
            {
                token.ThrowIfCancellationRequested();
                last = j;
                var bar = Bars[j];
                var best = above ? bar.High : bar.Low;
                var worst = above ? bar.Low : bar.High;
                var touchedAtOpen = j > i || sign * (bar.Open - edge) <= 0;
                var close = sign * (bar.Close - edge);
                var crossed = sign * (worst - far) < 0;
                var reach = sign * (best - edge);
                if (reach >= distance && hit == null)
                {
                    if (touchedAtOpen || close >= distance)
                    {
                        hit = j;
                    }
                    else
                    {
                        possible = true;
                    }
                }
                if (reach > 0 && !outside)
                {
                    // A known open beyond the edge gives an observable price. A wick alone
                    // cannot establish an intrabar execution price or order of both edges.
                    if (!touchedAtOpen && close <= 0 || crossed && !pierced && !touchedAtOpen)
                    {
                        uncertain[0] = true;
                    }
                    else
                    {
                        var price = j > i && sign * (bar.Open - edge) > 0 ? bar.Open : edge;
                        signals[0] = Follow(j, price, h, distance, sign, pierced ? false : crossed ? null : true, before);
                    }
                    outside = true;
                }
                pierced |= crossed;
                if (sign * (bar.Close - far) < 0)
                {
                    stopped = true;
                    break;
                }
                run = close > 0 ? run + 1 : 0;
                if (touchedAtOpen)
                {
                    before = Math.Max(before, reach);
                }
                for (var k = 1; k <= Math.Min(2, run); k++)
                {
                    signals[k] ??= Follow(j, bar.Close, h, distance, sign, !pierced, touchedAtOpen ? before : null);
                }
            }
            var complete = stopped || last - i == h;
            bool? reaction = hit.HasValue ? true : !complete || possible || atr == null ? null : false;
            var methods = signals.Select((s, k) =>
            {
                // Equality on a closing confirmation is late. For an intrabar exit
                // within the target candle we need a proven earlier event.
                string? result = null;
                if (reaction != null && !uncertain[k])
                {
                    if (reaction == false)
                    {
                        result = s == null ? "TN" : "FP";
                    }
                    else if (s == null || s.Index >= hit)
                    {
                        result = "FN";
                    }
                    else
                    {
                        // A target belongs to the price interval, not the publication
                        // time of its OHLC. A delayed signal may fall inside that interval.
                        var goal = Bars[hit!.Value];
                        var reachedAtOpen = sign * (goal.Open - edge) >= distance;
                        result = s.Known >= goal.Closed || reachedAtOpen && s.Known >= goal.Time ? "FN" :
                            possible || s.Known > goal.Time ? null : "TP";
                    }
                    if (k == 0 && s != null && s.Index == hit && !possible && sign * (s.Price - edge) < distance)
                    {
                        // A single bar does not prove a separate, earlier confirmation.
                        result = null;
                    }
                }
                return new Attempt(s, result, result != null ? null : atr == null ? "ATR" :
                    uncertain[k] || possible || reaction != null ? "order" : "incomplete");
            }).ToArray();
            return new(c, i, h, last, b, atr, target, possible ? null : hit, reaction, since,
                stopped ? "opposite" : complete ? "horizon" : Finish(i, last, null).Stop, methods);
        }

        internal decimal? PriorAtr(int i)
        {
            for (var j = i - 1; j >= 0 && Bars[j].Closed == Bars[j + 1].Time; j--)
            {
                if (Bars[j].Known <= Bars[i].Time)
                {
                    return Bars[j].Atr > 0 ? Bars[j].Atr : null;
                }
            }
            return null;
        }

        private Signal Follow(int j, decimal price, int h, decimal? distance, int sign, bool? clean, decimal? before)
        {
            var last = j;
            decimal? good = null;
            decimal? bad = null;
            while (Next(last + 1) && Bars[last + 1].Time < Bars[j].Known)
            {
                last++;
            }
            var origin = last;
            while (last - origin < h && Next(last + 1))
            {
                var bar = Bars[++last];
                good = Math.Max(good ?? 0, sign * ((sign > 0 ? bar.High : bar.Low) - price));
                bad = Math.Max(bad ?? 0, sign * (price - (sign > 0 ? bar.Low : bar.High)));
            }
            return new(j, price, Bars[j].Known, clean, before, last, good, bad,
                good >= distance ? true : last - origin == h && distance != null ? false : null, price + sign * distance);
        }
    }
}
