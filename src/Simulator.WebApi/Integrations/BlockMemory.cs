namespace Simulator.WebApi.Integrations;

// All dictionary and reservation operations run under Gate. Loaders run outside it.
internal sealed class BlockMemory
{
    private sealed record Entry(object Value, long Weight, long Access, bool Demand, long End);
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private long tick;
    private long used;
    internal Lock Gate { get; } = new();
    internal long Pending { get; private set; }
    internal long Weight => used + Pending;
    internal long CandleEvictions { get; private set; }
    internal IEnumerable<BlockKey> Candles => entries.Values.Select(e => e.Value).OfType<CandleBlock>().Select(b => b.Key);

    internal T? Find<T>(string key, bool demand) where T : class
    {
        if (entries.TryGetValue(key, out var entry) && entry.Value is T value)
        {
            if (demand)
            {
                entries[key] = entry with { Access = ++tick, Demand = true };
            }
            return value;
        }
        return null;
    }

    internal bool Reserve(long limit, long size, long? warmEnd = null)
    {
        if (size <= 0 || size > limit - Pending)
        {
            return false;
        }
        var target = limit - Pending - size;
        if (used > target && warmEnd.HasValue &&
            entries.Values.Where(x => !x.Demand && x.End < warmEnd.Value).Sum(x => x.Weight) < used - target)
        {
            return false;
        }
        Trim(limit - size);
        Pending += size;
        return true;
    }

    internal void Release(long size) => Pending -= size;

    internal bool Commit(string key, object block, long size, long reserved, long limit, bool demand, long end = 0)
    {
        if (size <= 0 || size > reserved || Weight > limit || entries.ContainsKey(key))
        {
            return false;
        }
        entries.Add(key, new(block, size, ++tick, demand, end));
        used += size;
        Release(reserved);
        return true;
    }

    internal void Trim(long limit)
    {
        if (Weight <= limit)
        {
            return;
        }
        foreach (var item in entries.OrderBy(x => x.Value.Demand)
            .ThenBy(x => x.Value.Demand ? x.Value.Access : x.Value.End).ToArray())
        {
            Remove(item.Key);
            if (Weight <= limit)
            {
                break;
            }
        }
    }

    internal void RemovePrefix(string prefix)
    {
        foreach (var key in entries.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
        {
            Remove(key);
        }
    }

    internal void Remove(string key)
    {
        if (entries.Remove(key, out var entry))
        {
            used -= entry.Weight;
            if (entry.Value is CandleBlock candle)
            {
                CandleEvictions++;
                CandleMetrics.Count("eviction", candle.Key.Minutes);
            }
        }
    }
}
