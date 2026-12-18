namespace Simulator.Core.Signals;

internal sealed partial class SignalStageCache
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
}
