using Microsoft.Extensions.Caching.Hybrid;

namespace Simulator.WebApi.Integrations;

// Only public, immutable archive rows cross this boundary. Authorization stays with the caller.
internal sealed partial class NewsCache(ResearchStore store, CandleBudget budget, NewsOptions settings, CancellationToken stopping) : HybridCache
{
    private sealed record Request(Guid Storage, Guid Revision, long Epoch, long Day)
    {
        internal string Key => Prefix(Storage, Revision) + $"{Epoch}:{Day}";
    }

    private sealed class Flight(CancellationToken stopping)
    {
        internal CancellationTokenSource Stop { get; } = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        internal TaskCompletionSource<NewsDay?> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Waiters { get; set; }
    }

    private readonly BlockMemory memory = budget.Memory;
    private readonly Dictionary<string, Flight> loading = [];
    internal long Hits, Waits, BlockReads, Reservations;

    private static string Prefix(Guid storage, Guid revision) => $"news:v1:{storage:N}:{revision:N}:";

    internal Task<bool> CurrentAsync(NewsSelection selection, NewsChannel channel, CancellationToken token) =>
        CheckAsync(selection.Generation, channel, token);

    private async Task<bool> CheckAsync(long generation, NewsChannel channel, CancellationToken token) =>
        await store.NewsEpochAsync(channel.Revision, generation, token) != null;

    internal Task<NewsDay?> RangeAsync(NewsSelection selection, NewsChannel channel, long start, long end, CancellationToken token) =>
        RangeAsync(selection, channel, start, end, false, token);

    internal async Task<NewsDay?> RangeAsync(NewsSelection selection, NewsChannel channel, long start, long end,
        bool forAcquisition, CancellationToken token)
    {
        var days = await store.NewsDaysAsync(channel.Revision, start, end, token);
        var blocks = new List<NewsDay>();
        foreach (var day in days)
        {
            if (await ReadAsync(selection, channel, day, token) is not { } value)
            {
                return null;
            }
            blocks.Add(value);
        }
        if (await store.NewsEpochAsync(channel.Revision, selection.Generation, token) != channel.Epoch)
        {
            return null;
        }
        return new([.. blocks.SelectMany(x => x.Versions).Where(x => x.Available < end && x.Observed < end)
                .OrderBy(x => x.Observed).DistinctBy(x => x.Id)],
            [.. blocks.SelectMany(x => x.Facts).Where(x => x.Available < end).DistinctBy(x => x.Id)],
            [.. blocks.SelectMany(x => x.Coverage).Where(x => x.From < end && x.Until > start && (forAcquisition || x.Observed < end)).Distinct()]);
    }

    internal async Task<NewsDay?> ReadAsync(NewsSelection selection, NewsChannel channel, long day, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (day != NewsDay.Start(day) || !selection.Channels.Contains(channel))
        {
            throw new ArgumentException("Недопустимый блок новостей.");
        }
        var request = new Request(selection.Storage, channel.Revision, channel.Epoch, day);
        var result = await GetOrCreateAsync<Request, NewsDay?>(request.Key, request,
            (_, ct) => LoadAsync(request, ct), cancellationToken: token);
        return result != null && await store.NewsEpochAsync(channel.Revision, selection.Generation, token) == channel.Epoch
            ? result : null;
    }

    private async ValueTask<NewsDay?> LoadAsync(Request request, CancellationToken token)
    {
        Interlocked.Increment(ref BlockReads);
        return await store.ReadDayAsync(request.Revision, request.Epoch, request.Day, token);
    }

    internal async Task<long?> RecordAsync(NewsSelection selection, NewsChannel channel, NewsDay data, CancellationToken token)
    {
        if (!selection.Channels.Contains(channel))
        {
            throw new ArgumentException("Канал вне выбора.");
        }
        var prefix = Prefix(selection.Storage, channel.Revision);
        long? epoch;
        try
        {
            epoch = await store.RecordDayAsync(channel.Revision, selection.Generation, data, token);
        }
        finally
        {
            // Also discard on an indeterminate commit outcome. Never install speculative data.
            await RemoveAsync(prefix, CancellationToken.None);
        }
        if (epoch == null || settings.CacheEnabled != true || budget.Limit == 0)
        {
            return epoch;
        }
        var updated = channel with { Epoch = epoch.Value };
        var current = selection with { Channels = [updated] };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        deadline.CancelAfter(TimeSpan.FromSeconds(settings.RequestSeconds));
        try
        {
            var days = data.Versions.Select(x => x.Available).Concat(data.Facts.Select(x => x.At))
                .Concat(data.Coverage.Select(x => x.From)).Select(NewsDay.Start).Distinct();
            foreach (var day in days)
            {
                if (await ReadAsync(current, updated, day, deadline.Token) == null)
                {
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or System.Data.Common.DbException or InvalidOperationException)
        {
            await RemoveAsync(prefix, CancellationToken.None);
        }
        return epoch;
    }

    public override async ValueTask<T> GetOrCreateAsync<TState, T>(string key, TState state,
        Func<TState, CancellationToken, ValueTask<T>> factory, HybridCacheEntryOptions? options = null,
        IEnumerable<string>? tags = null, CancellationToken cancellationToken = default)
    {
        if (state is not Request request || key != request.Key || typeof(T) != typeof(NewsDay) || options != null || tags != null)
        {
            throw new NotSupportedException();
        }
        cancellationToken.ThrowIfCancellationRequested();
        var reserve = 4096L + 4L * settings.ResponseBytes;
        Flight? flight = null;
        var leader = false;
        lock (memory.Gate)
        {
            if (settings.CacheEnabled == true && budget.Limit > 0)
            {
                if (memory.Find<NewsDay>(key, true) is { } value)
                {
                    Hits++;
                    return (T)(object)value;
                }
                if (loading.TryGetValue(key, out flight))
                {
                    Waits++;
                }
                else if (loading.Count < settings.Parallelism && memory.Reserve(budget.Limit, reserve))
                {
                    flight = new(stopping);
                    loading.Add(key, flight);
                    leader = true;
                    Reservations += reserve;
                }
                if (flight != null)
                {
                    flight.Waiters++;
                }
            }
        }
        if (flight == null)
        {
            return await factory(state, cancellationToken);
        }
        if (leader)
        {
            using (ExecutionContext.SuppressFlow())
            {
                _ = FillAsync(request, flight, reserve);
            }
        }
        try
        {
            return (T)(object)(await flight.Result.Task.WaitAsync(cancellationToken))!;
        }
        finally
        {
            var cancel = false;
            lock (memory.Gate)
            {
                if (--flight.Waiters == 0 && !flight.Result.Task.IsCompleted)
                {
                    if (loading.GetValueOrDefault(key) == flight)
                    {
                        loading.Remove(key);
                    }
                    cancel = true;
                }
            }
            if (cancel)
            {
                try { await flight.Stop.CancelAsync(); }
                catch (ObjectDisposedException) { /* Completion won the race. */ }
            }
        }
    }

    private async Task FillAsync(Request request, Flight flight, long reserve)
    {
        var placed = false;
        var key = request.Key;
        try
        {
            flight.Stop.CancelAfter(TimeSpan.FromSeconds(settings.OperationSeconds));
            var value = await LoadAsync(request, flight.Stop.Token);
            var weight = value?.Weight ?? 0;
            lock (memory.Gate)
            {
                if (value != null && loading.GetValueOrDefault(key) == flight && !flight.Stop.IsCancellationRequested)
                {
                    placed = memory.Commit(key, value, weight, reserve, budget.Limit, true);
                }
            }
            flight.Result.TrySetResult(value);
        }
        catch (OperationCanceledException)
        {
            flight.Result.TrySetCanceled();
        }
        catch (Exception error)
        {
            flight.Result.TrySetException(error);
            _ = flight.Result.Task.Exception;
        }
        finally
        {
            lock (memory.Gate)
            {
                if (!placed)
                {
                    memory.Release(reserve);
                }
                Reservations -= reserve;
                if (loading.GetValueOrDefault(key) == flight)
                {
                    loading.Remove(key);
                }
            }
            flight.Stop.Dispose();
        }
    }

    public override ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        if (!key.StartsWith("news:v1:", StringComparison.Ordinal))
        {
            throw new ArgumentException("Неверный ключ.");
        }
        lock (memory.Gate)
        {
            memory.RemovePrefix(key);
            foreach (var pending in loading.Keys.Where(k => k.StartsWith(key, StringComparison.Ordinal)).ToArray())
            {
                loading.Remove(pending);
            }
        }
        return ValueTask.CompletedTask;
    }

    public override ValueTask SetAsync<T>(string key, T value, HybridCacheEntryOptions? options = null,
        IEnumerable<string>? tags = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public override ValueTask RemoveByTagAsync(string tag, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
