using static Simulator.Application.Studies.PriceStructure;

namespace Simulator.Application.Studies;

internal static partial class Outcomes
{
    internal sealed record Delisting(long Time, long Known, string Evidence);
    internal sealed record Watch(int Start, int Last, int? Hit, string Stop, long Known)
    {
        public int Available { get; init; } = Last - Start;
        public int Length => Last - Start;
        public int? Delay => Hit - Start;
        internal bool? By(int h) => Delay <= h ? true : Length >= h || Stop == "delisted" ? false : null;
    }

    internal sealed record Depth(int Pivot, decimal Threshold, decimal Percent, decimal? Units,
        long DeclineBars, Watch Recovery, bool Jump, decimal Adverse, int Bottom);

    // All indexes refer to the immutable Samples array, never to a compressed series across gaps.
    internal sealed partial class Series(Scale scale, Delisting? termination, CancellationToken token)
    {
        internal readonly Bar[] Bars = scale.Samples.Select(s => s.Bar).ToArray();
        internal readonly Dictionary<long, int> Index = scale.Samples.Select((s, i) => (s.Bar.Time, i))
            .ToDictionary(x => x.Time, x => x.i);

        internal bool Next(int i) => i < Bars.Length && (i == 0 || Bars[i - 1].Closed == Bars[i].Time) &&
            (termination == null || Bars[i].Closed <= termination.Time);

        private readonly int[] ends = Ends(scale, termination);

        private static int[] Ends(Scale input, Delisting? limit)
        {
            var samples = input.Samples;
            var result = new int[samples.Length];
            for (var i = result.Length - 1; i >= 0; i--)
            {
                result[i] = i + 1 < samples.Length && samples[i].Bar.Closed == samples[i + 1].Bar.Time &&
                    (limit == null || samples[i + 1].Bar.Closed <= limit.Time) ? result[i + 1] : i;
            }
            return result;
        }

        internal Watch Finish(int start, int last, int? hit)
        {
            var known = Bars[last].Known;
            if (hit != null)
            {
                return new(start, last, hit, "hit", known) { Available = ends[start] - start };
            }
            if (termination != null && termination.Time >= Bars[last].Closed &&
                termination.Time <= Bars[last].Closed + scale.Interval)
            {
                return new(start, last, null, termination.Time == Bars[last].Closed ? "delisted" : "uncertain-order",
                    Math.Max(known, termination.Known));
            }
            return new(start, last, null, last + 1 < Bars.Length ? "gap" : "cutoff", known);
        }

        internal IEnumerable<Depth> Pullbacks(decimal[] thresholds)
        {
            var first = 0;
            for (var p = 0; p < scale.Points.Length; p++)
            {
                token.ThrowIfCancellationRequested();
                var point = scale.Points[p];
                if (point.Price <= 0)
                {
                    continue;
                }
                while (first < Bars.Length && (Bars[first].Known < point.Known || Bars[first].Closed < point.Known))
                {
                    first++;
                }
                // A delayed pivot cannot survive a gap or a strict overshoot before availability.
                var begin = Index.TryGetValue(point.Time, out var anchor) ? anchor + 1 : 0;
                if (first >= Bars.Length || begin > first || ends[begin] < first ||
                    Enumerable.Range(begin, first - begin).Any(j => point.Top ? Bars[j].High > point.Price : Bars[j].Low < point.Price))
                {
                    continue;
                }
                var sign = point.Top ? 1 : -1;
                var pending = thresholds.ToHashSet();
                for (var i = first; pending.Count > 0 && Next(i); i++)
                {
                    token.ThrowIfCancellationRequested();
                    var b = Bars[i];
                    if (point.Top ? b.High > point.Price : b.Low < point.Price)
                    {
                        break;
                    }
                    var move = sign * (point.Price - b.Close);
                    var percent = 100 * move / point.Price;
                    var reached = pending.Where(v => percent >= v).Order().ToArray();
                    if (reached.Length == 0)
                    {
                        continue;
                    }
                    var last = i;
                    int? hit = null;
                    var bottom = i;
                    var adverse = 0m;
                    while (Next(last + 1))
                    {
                        token.ThrowIfCancellationRequested();
                        var next = Bars[++last];
                        var recovered = point.Top ? next.High >= point.Price : next.Low <= point.Price;
                        // On the recovery bar only the open is known to precede an intrabar hit.
                        var price = recovered ? next.Open : point.Top ? next.Low : next.High;
                        var extra = sign * (b.Close - price);
                        if (extra > adverse)
                        {
                            adverse = extra;
                            bottom = last;
                        }
                        if (recovered)
                        {
                            hit = last;
                            break;
                        }
                    }
                    foreach (var depth in reached)
                    {
                        pending.Remove(depth);
                        yield return new(p, depth, percent, point.Atr > 0 ? move / point.Atr : null,
                            (b.Time - point.Time) / scale.Interval, Finish(i, last, hit),
                            hit.HasValue && sign * (Bars[last].Open - point.Price) > 0, adverse, bottom);
                    }
                }
            }
        }
    }

    internal sealed record Risk(int Step, int Remaining, int Hits, int Delisted, int Lost, decimal? Probability);
    internal sealed record Frequency(int H, int Yes, int No, int Unknown, int Full, decimal? CompleteRate,
        decimal Lower, decimal Upper, decimal? LaterHalf, int CompleteWindows, decimal? FullRate);
    internal sealed record Distribution(Frequency[] Rates, Risk[] AtRisk, int? Q25, int? Q50, int? Q75, string? Limitation);

    internal static Distribution Describe(IEnumerable<Watch> observations, int[] horizons, bool independent = false)
    {
        var items = observations.OrderBy(x => x.Start).ToArray();
        var remaining = items.Length;
        var survival = 1m;
        var incidence = 0m;
        var risk = new List<Risk>();
        // No censoring through the last outcome needs no independence assumption.
        var lastOutcome = items.Where(x => x.Hit != null || x.Stop == "delisted")
            .Select(x => x.Length).DefaultIfEmpty(-1).Max();
        var limitation = items.Any(x => x.Stop == "uncertain-order") ? "Порядок делистинга неизвестен" :
            !independent && items.Any(x => x.Hit == null && x.Stop != "delisted" && x.Length < lastOutcome)
                ? "Независимость прекращения наблюдения не подтверждена" :
            lastOutcome < 0 ? "Нет подтверждённых исходов" : null;
        var reliable = limitation == null;
        foreach (var row in items.GroupBy(x => x.Length).OrderBy(g => g.Key))
        {
            var hits = row.Count(x => x.Hit.HasValue);
            var delisted = row.Count(x => x.Stop == "delisted");
            incidence += survival * hits / remaining;
            survival *= 1m - (decimal)(hits + delisted) / remaining;
            risk.Add(new(row.Key, remaining, hits, delisted, row.Count() - hits - delisted, reliable ? incidence : null));
            remaining -= row.Count();
        }
        int? Quantile(decimal q) => risk.FirstOrDefault(x => x.Probability >= q)?.Step;
        static decimal? Rate(Watch[] rows, int h) => rows.Length == 0 ? null :
            (decimal)rows.Count(x => x.By(h) == true) / rows.Length;
        var rates = new List<Frequency>();
        foreach (var h in horizons)
        {
            if (items.Length == 0)
            {
                break;
            }
            var yes = items.Count(x => x.By(h) == true);
            var no = items.Count(x => x.By(h) == false);
            var full = items.Where(x => x.By(h) != null).ToArray();
            var windows = items.Where(x => x.Available >= h).ToArray();
            var medianStart = items[items.Length / 2].Start;
            rates.Add(new(h, yes, no, items.Length - yes - no, full.Length, Rate(full, h),
                (decimal)yes / items.Length, 1m - (decimal)no / items.Length,
                Rate(full.Where(x => x.Start >= medianStart).ToArray(), h), windows.Length, Rate(windows, h)));
        }
        return new([.. rates], [.. risk], Quantile(0.25m), Quantile(0.5m), Quantile(0.75m), limitation);
    }
}
