using Microsoft.Extensions.Caching.Hybrid;

namespace Simulator.WebApi.Integrations;

// Один экземпляр принадлежит одному экземпляру приложения. Других клиентов и общего L2 нет.
internal sealed class CandleCache(CandleBudget budget, CancellationToken stopping, ResearchJournal? journal = null) : HybridCache, ICandleCache, IDisposable
{
    private sealed record Request(BlockKey Key, long Weight, Func<CancellationToken, ValueTask<CandleBlock?>> Factory);
    private readonly BlockMemory memory = budget.Memory;
    private bool disposed;
    private sealed class Flight(BlockKey key) : TaskCompletionSource<CandleBlock?>(TaskCreationOptions.RunContinuationsAsynchronously)
    {
        internal BlockKey Key => key;
        internal bool Demand { get; set; }
    }

    private readonly Dictionary<string, Flight> loading = [];
    private int active;
    private readonly AsyncLocal<bool> warming = new();
    internal long Hits, Misses, Waits;
    internal long Evictions { get { lock (memory.Gate) { return memory.CandleEvictions; } } }
    internal bool Warming { get => warming.Value; set => warming.Value = value; }
    internal long Weight { get { lock (memory.Gate) { return memory.Weight; } } }
    internal BlockKey[] Keys { get { lock (memory.Gate) { return memory.Candles.ToArray(); } } }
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
        lock (memory.Gate)
        {
            memory.Trim(budget.Limit);
            ObjectDisposedException.ThrowIf(disposed, this);
            if (memory.Find<CandleBlock>(key, !background) is { } block)
            {
                Hits++;
                CandleMetrics.Count("hit", minutes);
                return (T)(object)block;
            }

            owner = !loading.TryGetValue(key, out promise!);
            if (owner)
            {
                Misses++;
                CandleMetrics.Count("miss", minutes);
                if (active >= 8 || !memory.Reserve(budget.Limit, request.Weight, background ? request.Key.End : null))
                {
                    return default!;
                }
                promise = new(request.Key);
                active++;
                loading.Add(key, promise);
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
            lock (memory.Gate)
            {
                if (!disposed && block != null && loading.GetValueOrDefault(key) == promise &&
                    memory.Commit(key, block, block.Weight, request.Weight, budget.Limit, promise.Demand, block.Key.End))
                {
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
            lock (memory.Gate)
            {
                if (reserved)
                {
                    memory.Release(request.Weight);
                }
                active--;
                if (loading.GetValueOrDefault(key) == promise)
                {
                    loading.Remove(key);
                }
            }
        }
    }

    internal void CheckPressure()
    {
        lock (memory.Gate)
        {
            memory.Trim(budget.Limit);
        }
    }

    public void Invalidate(string symbol, int minutes, long opened)
    {
        lock (memory.Gate)
        {
            // Старые читатели могут дождаться своей версии, но она уже не попадёт в хранилище.
            foreach (var flight in loading.Values.Where(x => x.Key.Symbol == symbol && x.Key.Minutes == minutes &&
                x.Key.Start <= opened && opened < x.Key.End).ToArray())
            {
                loading.Remove(flight.Key.ToString());
            }
            foreach (var item in memory.Candles.Where(x => x.Symbol == symbol && x.Minutes == minutes &&
                x.Start <= opened && opened < x.End).ToArray())
            {
                memory.Remove(item.ToString());
            }
        }
    }

    public override ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        lock (memory.Gate)
        {
            memory.Remove(key);
        }
        return ValueTask.CompletedTask;
    }

    public override ValueTask SetAsync<T>(string key, T value, HybridCacheEntryOptions? options = null,
        IEnumerable<string>? tags = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public override ValueTask RemoveByTagAsync(string tag, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public void Dispose()
    {
        lock (memory.Gate)
        {
            disposed = true;
            foreach (var key in memory.Candles.ToArray())
            {
                memory.Remove(key.ToString());
            }
        }
    }
}
