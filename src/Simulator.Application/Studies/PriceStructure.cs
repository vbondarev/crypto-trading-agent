using Simulator.Application.Storage.CandleHistory;

namespace Simulator.Application.Studies;

internal static partial class PriceStructure
{
    internal sealed record Bar(long Time, long Closed, long Known, decimal Open, decimal High, decimal Low, decimal Close, decimal? Atr)
    {
        public decimal? Volume { get; init; }
    }
    internal sealed record Pivot(long Time, long Known, decimal Price, bool Top, decimal? Atr);
    internal sealed record Trend(int? High, int? Low, string State);
    internal sealed record Observation(Bar Bar, Trend Basic, Trend Filtered, decimal? FilterDistance,
        bool? Agree);
    internal sealed record Leg(int Id, string Rule, int Direction, Pivot From, Pivot To, long Start, long End,
        bool Complete, decimal? Distance, bool Interrupted)
    {
        public long Duration => To.Time - From.Time;
        public decimal Amplitude => Math.Abs(To.Price - From.Price);
        public decimal? Percent => From.Price > 0 ? 100 * Amplitude / From.Price : null;
    }
    internal sealed record Coverage(string Rule, int Completed, int Unknown, int Total, int Groups)
    {
        public decimal? MissingPercent => Total == 0 ? null : 100m * Unknown / Total;
    }
    internal sealed record Scale(string Name, long Interval, Observation[] Samples, Pivot[] Points,
        Leg[] Legs, Zone[] Zones, Touch[] Contacts, Coverage[] Coverage, string? Warning);
    internal sealed record Report(string Run, string Symbol, string Revision, string Input, string Configuration,
        long Start, long End, Scale[] Scales, Dictionary<int, int> Groups, string Rules = "structure-1")
    {
        public Comparison[] Comparisons { get; init; } = [];
    }

    internal sealed record Comparison(long Known, int[] SampleIndexes, bool? BasicAgreement, bool? FilteredAgreement);

    internal static Comparison[] Compare(Scale[] scales)
    {
        var positions = Enumerable.Repeat(-1, scales.Length).ToArray();
        var result = new List<Comparison>();
        // Индексы относятся к массивам Samples в том же порядке, что и Scales.
        foreach (var time in scales.SelectMany(s => s.Samples.Select(p => p.Bar.Known)).Distinct().Order())
        {
            var basic = new HashSet<string>();
            var filtered = new HashSet<string>();
            var rawCount = 0;
            var filteredCount = 0;
            for (var i = 0; i < scales.Length; i++)
            {
                var samples = scales[i].Samples;
                while (positions[i] + 1 < samples.Length && samples[positions[i] + 1].Bar.Known <= time)
                {
                    positions[i]++;
                }
                if (positions[i] < 0)
                {
                    continue;
                }
                var sample = samples[positions[i]];
                if (sample.Basic is { High: not null, Low: not null })
                {
                    basic.Add(sample.Basic.State);
                    rawCount++;
                }
                if (sample.Filtered is { High: not null, Low: not null })
                {
                    filtered.Add(sample.Filtered.State);
                    filteredCount++;
                }
            }
            result.Add(new(time, [.. positions], rawCount < 2 ? null : basic.Count == 1,
                filteredCount < 2 ? null : filtered.Count == 1));
        }
        return [.. result];
    }

    internal static long Interval(string name) => name switch
    {
        "D1" => 86400000, "H4" => 14400000, "H1" => 3600000, "M15" => 900000,
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    internal static Scale Calculate(string name, IEnumerable<Minute> candles, long start, long end,
        StructureOptions options, int offset, CancellationToken token, Action<Bar>? capture = null)
    {
        if (!options.Valid || start >= end)
        {
            throw new ArgumentException("Некорректные условия технического анализа.");
        }
        var interval = Interval(name);
        var basic = new Swing("basic", null);
        var filtered = new Swing("atr", options.Multiplier);
        var reversals = options.Reversals.Select((value, i) => new Reversal($"r{i}", value)).ToArray();
        var tracks = new Track[] { basic, filtered }.Concat(reversals).ToArray();
        var local = name is "H1" or "M15";
        var zones = new Levels(options);
        var window = new Queue<Bar>();
        var observations = new List<Observation>();
        var points = new List<Pivot>();
        var count = 0;
        var incomplete = false;
        Bar? previous = null;
        var sum = 0m;
        var half = options.Window / 2;
        long known = 0;
        foreach (var m in candles)
        {
            token.ThrowIfCancellationRequested();
            if (m.Closed >= end || m.Available >= end || m.Closed - m.Opened != interval ||
                m.Opened % interval != 0 || m.High == null || m.Low == null || m.Close == null)
            {
                continue;
            }
            if (previous != null && previous.Closed != m.Opened)
            {
                incomplete = true;
                foreach (var track in tracks)
                {
                    track.Reset(previous.Closed);
                }
                window.Clear();
                zones.Reset(previous.Closed);
                previous = null;
                count = 0;
                sum = 0;
            }
            known = Math.Max(known, Math.Max(m.Closed, m.Available));
            var high = m.High.Value;
            var low = m.Low.Value;
            var range = previous == null ? high - low : Math.Max(high, previous.Close) - Math.Min(low, previous.Close);
            count++;
            if (count <= options.Period)
            {
                sum += range;
            }
            var atr = count < options.Period ? (decimal?)null : count == options.Period ? sum / options.Period :
                previous!.Atr + (range - previous.Atr) / options.Period;
            var bar = new Bar(m.Opened, m.Closed, known, m.Open!.Value, high, low, m.Close.Value, atr) { Volume = m.Volume };
            capture?.Invoke(bar);
            if (previous != null)
            {
                zones.Observe(bar, previous.Close, m.Open!.Value, token);
            }
            window.Enqueue(bar);
            if (window.Count == options.Window)
            {
                var middle = window.ElementAt(half);
                var other = window.Where(b => b.Time != middle.Time);
                var top = other.All(b => b.High < middle.High);
                var bottom = other.All(b => b.Low > middle.Low);
                void Mark(bool peak)
                {
                    var point = new Pivot(middle.Time, known, peak ? middle.High : middle.Low, peak, middle.Atr);
                    points.Add(point);
                    zones.Add(point, previous?.Atr);
                    if (!(top && bottom))
                    {
                        basic.Accept(point);
                        filtered.Accept(point);
                    }
                }
                if (top)
                {
                    Mark(true);
                }
                if (bottom)
                {
                    Mark(false);
                }
                window.Dequeue();
            }
            if (local)
            {
                foreach (var reversal in reversals)
                {
                    reversal.Accept(bar);
                }
            }
            if (known >= start)
            {
                var raw = basic.Direction();
                var adjusted = filtered.Direction();
                observations.Add(new(bar, raw, adjusted, filtered.FilterDistance,
                    raw.High == null || raw.Low == null || adjusted.High == null || adjusted.Low == null
                        ? null : raw == adjusted));
                if (local)
                {
                    foreach (var track in tracks)
                    {
                        track.Observe();
                    }
                }
            }
            previous = bar;
        }
        var legs = new List<Leg>();
        var coverage = new List<Coverage>();
        if (local)
        {
            foreach (var track in tracks)
            {
                track.Finish(end, false);
                var completed = 0;
                foreach (var leg in track.Legs.Where(l => l.End > start))
                {
                    legs.Add(leg with { Id = offset + legs.Count });
                    if (leg.Complete)
                    {
                        completed++;
                    }
                }
                coverage.Add(new(track.Rule, completed, track.Unknown, observations.Count, 0));
            }
        }
        var expected = Math.Max(0, (end - 1) / interval - start / interval);
        var warning = observations.Count == 0 ? "Нет полных свечей, доступных до границы среза" :
            incomplete || observations.Count < expected || observations[0].Bar.Atr == null
                ? "Неполная история или поздняя доступность свечей" : null;
        return new(name, interval, [.. observations], [.. points.Where(p => p.Known >= start)], [.. legs],
            zones.History(start), zones.Contacts(start, legs), [.. coverage], warning);
    }

    // Группы вычисляются только после расчёта признаков. Один вызов относится к одному контракту.
    internal static Dictionary<int, int> Group(IEnumerable<Leg> legs)
    {
        var groups = new Dictionary<int, int>();
        var last = long.MinValue;
        var group = 0;
        foreach (var leg in legs.OrderBy(l => l.Start).ThenBy(l => l.Id))
        {
            if (leg.Start >= last)
            {
                group++;
            }
            groups.Add(leg.Id, group);
            last = Math.Max(last, leg.End);
        }
        return groups;
    }
}
