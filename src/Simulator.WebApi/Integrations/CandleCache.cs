using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.Memory;

namespace Simulator.WebApi.Integrations;

// Один экземпляр принадлежит одному ResearchStore. Других клиентов и общего L2 нет.
internal sealed class CandleCache(CandleBudget budget, CancellationToken stopping, ResearchJournal? journal = null) : HybridCache, ICandleCache, IDisposable
{
    private sealed record Entry(BlockKey Key, long Weight, long Access, bool Demand);
    private sealed record Request(BlockKey Key, long Weight, Func<CancellationToken, ValueTask<CandleBlock?>> Factory);
    // Память с единственным владельцем и явным вытеснением по весу.
    private readonly MemoryCache memory = new(new MemoryCacheOptions());
    private readonly Lock gate = new();
    private readonly Dictionary<string, Entry> entries = [];
    private sealed class Flight(BlockKey key) : TaskCompletionSource<CandleBlock?>(TaskCreationOptions.RunContinuationsAsynchronously)
    {
        internal BlockKey Key => key;
        internal bool Demand { get; set; }
    }

    private readonly Dictionary<string, Flight> loading = [];
    private int active;
    private readonly AsyncLocal<bool> warming = new();
    private long tick, weight, pending;
    internal long Hits, Misses, Waits, Evictions;
    internal bool Warming { get => warming.Value; set => warming.Value = value; }
    internal long Weight { get { lock (gate) { return weight + pending; } } }
    internal BlockKey[] Keys { get { lock (gate) { return entries.Values.Select(x => x.Key).ToArray(); } } }
    public bool Enabled => budget.Limit > 0;

    public async ValueTask<CandleBlock?> Read(BlockKey key, long size, Func<CancellationToken, ValueTask<CandleBlock?>> load,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            return await GetOrCreateAsync<Request, CandleBlock?>(key.ToString(), new Request(key, size, load),
                static (state, ct) => state.Factory(ct), cancellationToken: token);
        }
        catch (ObjectDisposedException) when (!stopping.IsCancellationRequested && !token.IsCancellationRequested)
        {
            CandleMetrics.Count("fallback", key.Minutes);
            return null;
        }
    }

    public override async ValueTask<T> GetOrCreateAsync<TState, T>(string key, TState state,
        Func<TState, CancellationToken, ValueTask<T>> factory, HybridCacheEntryOptions? options = null,
        IEnumerable<string>? tags = null, CancellationToken cancellationToken = default)
    {
        if (state is not Request request || typeof(T) != typeof(CandleBlock) || options != null || tags != null)
        {
            throw new NotSupportedException();
        }
        var background = Warming;
        var minutes = request.Key.Minutes;
        Flight promise;
        bool owner;
        lock (gate)
        {
            Trim(Math.Max(0, budget.Limit - pending));
            if (memory.TryGetValue<CandleBlock>(key, out var block) && block != null)
            {
                if (!background)
                {
                    entries[key] = entries[key] with { Access = ++tick, Demand = true };
                }
                Hits++;
                CandleMetrics.Count("hit", minutes);
                return (T)(object)block;
            }

            owner = !loading.TryGetValue(key, out promise!);
            if (owner)
            {
                Misses++;
                CandleMetrics.Count("miss", minutes);
                if (active >= 8 || !Reserve(request.Key, request.Weight, background))
                {
                    return default!;
                }
                promise = new(request.Key);
                active++;
                loading.Add(key, promise);
                pending += request.Weight;
            }
            else
            {
                Waits++;
                CandleMetrics.Count("wait", minutes);
            }
            promise.Demand |= !background;
        }

        if (owner)
        {
            _ = Complete(key, request, promise, async ct => (CandleBlock?)(object?)await factory(state, ct));
        }
        return (T)(object)(await promise.Task.WaitAsync(cancellationToken))!;
    }

    private async Task Complete(string key, Request request, Flight promise,
        Func<CancellationToken, ValueTask<CandleBlock?>> load)
    {
        using var scope = journal?.Start(Operation.CacheFill, level: LogEventLevel.Debug);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        var reserved = true;
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            var block = await load(timeout.Token);
            lock (gate)
            {
                if (block != null && loading.GetValueOrDefault(key) == promise && weight + pending <= budget.Limit)
                {
                    memory.Set(key, block);
                    entries.Add(key, new(block.Key, block.Weight, ++tick, promise.Demand));
                    weight += request.Weight;
                    pending -= request.Weight;
                    reserved = false;
                }
            }
            CandleMetrics.Count("filled", request.Key.Minutes, block == null ? 0 : 1);
            scope?.Finish(Operation.CacheFilled, level: LogEventLevel.Debug);
            promise.TrySetResult(block);
        }
        catch (OperationCanceledException error) when (!stopping.IsCancellationRequested)
        {
            scope?.Finish(Operation.CacheTimeout, level: LogEventLevel.Warning, error: error);
            promise.TrySetResult(null);
        }
        catch (Exception error)
        {
            scope?.Finish(error is OperationCanceledException ? Operation.CacheCancelled : Operation.CacheFailure,
                level: LogEventLevel.Warning, error: error);
            promise.TrySetException(error);
            _ = promise.Task.Exception;
        }
        finally
        {
            lock (gate)
            {
                if (reserved)
                {
                    pending -= request.Weight;
                }
                active--;
                if (loading.GetValueOrDefault(key) == promise)
                {
                    loading.Remove(key);
                }
            }
        }
    }

    private bool Reserve(BlockKey key, long size, bool background)
    {
        var target = budget.Limit - pending - size;
        if (target < 0)
        {
            return false;
        }
        if (background && weight > target)
        {
            var candidates = entries.Where(x => !x.Value.Demand && x.Value.Key.End < key.End)
                .OrderBy(x => x.Value.Key.End).ToArray();
            if (candidates.Sum(x => x.Value.Weight) < weight - target)
            {
                return false;
            }
            foreach (var victim in candidates)
            {
                Remove(victim.Key);
                if (weight <= target)
                {
                    break;
                }
            }
        }
        Trim(target);
        return true;
    }

    internal void CheckPressure()
    {
        lock (gate)
        {
            Trim(Math.Max(0, budget.Limit - pending));
        }
    }

    private void Trim(long target)
    {
        if (weight <= target)
        {
            return;
        }
        var ordered = entries.OrderBy(x => x.Value.Demand)
            .ThenBy(x => x.Value.Demand ? x.Value.Access : x.Value.Key.End).ToArray();
        foreach (var victim in ordered)
        {
            Remove(victim.Key);
            if (weight <= target)
            {
                break;
            }
        }
    }

    private void Remove(string key)
    {
        if (entries.Remove(key, out var entry))
        {
            memory.Remove(key);
            weight -= entry.Weight;
            Evictions++;
            CandleMetrics.Count("eviction", entry.Key.Minutes);
        }
    }

    public void Invalidate(string symbol, int minutes, long opened)
    {
        lock (gate)
        {
            // Старые читатели могут дождаться своей версии, но она уже не попадёт в хранилище.
            foreach (var flight in loading.Values.Where(x => x.Key.Symbol == symbol && x.Key.Minutes == minutes &&
                x.Key.Start <= opened && opened < x.Key.End).ToArray())
            {
                loading.Remove(flight.Key.ToString());
            }
            foreach (var item in entries.Where(x => x.Value.Key.Symbol == symbol && x.Value.Key.Minutes == minutes &&
                x.Value.Key.Start <= opened && opened < x.Value.Key.End).ToArray())
            {
                Remove(item.Key);
            }
        }
    }

    public override ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            Remove(key);
        }
        return ValueTask.CompletedTask;
    }

    public override ValueTask SetAsync<T>(string key, T value, HybridCacheEntryOptions? options = null,
        IEnumerable<string>? tags = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public override ValueTask RemoveByTagAsync(string tag, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public void Dispose() => memory.Dispose();
}
