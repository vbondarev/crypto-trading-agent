namespace Simulator.Core.Signals;

public readonly record struct SignalCacheStatistics(int Count, long Hits, long Misses, long Evictions);

internal sealed class SignalStageCache
{
    internal const int Capacity = 8;
    private readonly object gate = new();
    private readonly LinkedList<Entry> order = new();
    private readonly Dictionary<Request, LinkedListNode<Entry>> lookup = new();
    private long hits;
    private long misses;
    private long evictions;

    internal SignalCacheStatistics Statistics
    {
        get
        {
            lock (gate)
            {
                return new(lookup.Count, hits, misses, evictions);
            }
        }
    }

    internal ScheduledSignalStage GetOrAdd(SignalStageRules rules, SignalScheduleMode mode, long start, long end,
        int? legacyMinutes, Func<SignalStageRules, ScheduledSignalStage> evaluate)
    {
        var request = new Request(rules, mode, start, end, legacyMinutes);
        lock (gate)
        {
            if (lookup.TryGetValue(request, out var existing))
            {
                hits++;
                return Touch(existing);
            }
            misses++;
        }

        var calculated = evaluate(request.Rules);
        lock (gate)
        {
            if (lookup.TryGetValue(request, out var existing))
            {
                return Touch(existing);
            }

            var node = order.AddLast(new Entry(request, calculated));
            lookup.Add(request, node);
            if (lookup.Count > Capacity)
            {
                lookup.Remove(order.First!.Value.Key);
                order.RemoveFirst();
                evictions++;
            }
        }
        return calculated;
    }

    private ScheduledSignalStage Touch(LinkedListNode<Entry> node)
    {
        order.Remove(node);
        order.AddLast(node);
        return node.Value.Stage;
    }

    private sealed record Entry(Request Key, ScheduledSignalStage Stage);

    private sealed class Request : IEquatable<Request>
    {
        private readonly object[] key;
        private readonly int hashCode;

        internal Request(SignalStageRules rules, SignalScheduleMode mode, long start, long end, int? legacyMinutes)
        {
            Rules = new(rules.Groups.Select(group => group.ToArray()).ToArray(),
                mode == SignalScheduleMode.PerGroup
                    ? rules.Clocks!.Select(clock => clock with { Intervals = clock.Intervals?.Order().ToArray() }).ToArray()
                    : null);
            var fields = new List<object> { mode, start, end, mode == SignalScheduleMode.LegacyTriggerOnly ? legacyMinutes!.Value : 0 };
            fields.Add(Rules.Groups.Length);
            foreach (var group in Rules.Groups)
            {
                fields.Add(group.Length);
                fields.AddRange(group);
            }
            foreach (var clock in Rules.Clocks ?? [])
            {
                fields.Add(clock.Mode);
                fields.Add(clock.Intervals?.Count ?? -1);
                if (clock.Intervals is { } intervals)
                {
                    foreach (var interval in intervals)
                    {
                        fields.Add(interval);
                    }
                }
            }
            key = fields.ToArray();
            var hash = new HashCode();
            foreach (var item in key)
            {
                hash.Add(item);
            }

            hashCode = hash.ToHashCode();
        }

        internal SignalStageRules Rules { get; }

        public bool Equals(Request? other) => other is not null && key.AsSpan().SequenceEqual(other.key);
        public override bool Equals(object? other) => other is Request request && Equals(request);
        public override int GetHashCode() => hashCode;
    }
}
