namespace Simulator.Application.Studies;

internal static partial class PriceStructure
{
    internal abstract class Track(string rule)
    {
        internal string Rule => rule;
        internal List<Leg> Legs { get; } = [];
        internal int Unknown { get; private set; }
        protected Pivot? Origin { get; set; }
        protected Pivot? Extreme { get; set; }
        protected long Start { get; set; }
        protected decimal? Threshold { get; set; }

        internal void Observe()
        {
            if (Origin == null)
            {
                Unknown++;
            }
        }

        internal void Finish(long end, bool interrupted, bool complete = false)
        {
            if (Origin != null && Extreme != null && Start < end)
            {
                Legs.Add(new(0, rule, Extreme.Top ? 1 : -1, Origin, Extreme, Start, end,
                    complete, Threshold, interrupted));
            }
        }


        protected void Turn(Pivot next, decimal? threshold)
        {
            Finish(next.Known, false, true);
            Origin = Extreme;
            Extreme = next;
            Start = next.Known;
            Threshold = threshold;
        }

        internal virtual void Reset(long end)
        {
            Finish(end, true);
            Origin = Extreme = null;
        }
    }

    internal sealed class Swing(string rule, decimal? multiplier) : Track(rule)
    {
        private readonly List<Pivot> sequence = [];
        internal decimal? FilterDistance => Extreme?.Atr * multiplier;

        internal void Accept(Pivot point)
        {
            if (Extreme == null)
            {
                Extreme = point;
                sequence.Add(point);
                return;
            }
            if (point.Top == Extreme.Top)
            {
                if (point.Top ? point.Price > Extreme.Price : point.Price < Extreme.Price)
                {
                    sequence[^1] = point;
                    Extreme = point;
                }
                return;
            }
            var distance = multiplier * Extreme.Atr;
            if (multiplier != null && (distance is null or <= 0 || Math.Abs(point.Price - Extreme.Price) < distance))
            {
                // Недоступная первая опора не должна блокировать всю последующую серию.
                if (distance is null or <= 0 && point.Atr is > 0)
                {
                    sequence.Clear();
                    sequence.Add(point);
                    Extreme = point;
                }
                return;
            }
            Turn(point, distance);
            sequence.Add(point);
        }

        internal Trend Direction()
        {
            int? Sign(bool top)
            {
                var i = sequence.Count - 1;
                if (i >= 0 && sequence[i].Top != top)
                {
                    i--;
                }
                return i < 2 ? null : sequence[i].Price.CompareTo(sequence[i - 2].Price);
            }
            var h = Sign(true);
            var l = Sign(false);
            return new(h, l, (h, l) switch
            {
                (null, _) or (_, null) => "Недостаточно истории",
                (1, 1) => "Рост",
                (-1, -1) => "Снижение",
                (0, _) or (_, 0) => "Равенство",
                _ => "Смешанное",
            });
        }

        internal override void Reset(long end)
        {
            base.Reset(end);
            sequence.Clear();
        }
    }

    private sealed class Reversal(string rule, decimal percent) : Track(rule)
    {
        internal void Accept(Bar bar)
        {
            var next = new Pivot(bar.Time, bar.Known, bar.Close, true, bar.Atr);
            if (Extreme == null)
            {
                Extreme = next;
                return;
            }
            var change = bar.Close - Extreme.Price;
            var up = change > 0;
            if (Origin != null && change != 0 && up == Extreme.Top)
            {
                Extreme = next with { Top = up };
                Threshold = bar.Close * percent / 100;
                return;
            }
            var distance = Extreme.Price * percent / 100;
            if (Math.Abs(change) >= distance && change != 0)
            {
                Extreme = Extreme with { Top = !up };
                Turn(next with { Top = up }, distance);
            }
        }
    }
}
