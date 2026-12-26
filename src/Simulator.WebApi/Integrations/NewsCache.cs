using Microsoft.Extensions.Caching.Hybrid;

namespace Simulator.WebApi.Integrations;

// Only public, immutable archive rows cross this boundary. Authorization stays with the caller.
internal sealed partial class NewsCache(ResearchStore store, CandleBudget budget, NewsOptions settings, CancellationToken stopping) : HybridCache, INewsArchive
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
    private readonly SemaphoreSlim readers = new(settings.Parallelism);
    private readonly SemaphoreSlim direct = new(1);
    internal long Hits, Waits, BlockReads, Reservations, DirectReads;
    internal int ActiveDirect, PeakDirect;

    private static string Prefix(Guid storage, Guid revision) => $"news:v1:{storage:N}:{revision:N}:";

    public Task<bool> CurrentAsync(NewsSelection selection, NewsChannel channel, CancellationToken token) =>
        CheckAsync(selection.Generation, channel, token);

    private async Task<bool> CheckAsync(long generation, NewsChannel channel, CancellationToken token) =>
        await store.NewsEpochAsync(channel.Revision, generation, token) != null;

    public Task<NewsDay?> RangeAsync(NewsSelection selection, NewsChannel channel, long start, long end, CancellationToken token) =>
        RangeAsync(selection, channel, start, end, false, token);

    public async Task<NewsDay?> RangeAsync(NewsSelection selection, NewsChannel channel, long start, long end,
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
            static (_, _) => throw new NotSupportedException(), cancellationToken: token);
        return result != null && await store.NewsEpochAsync(channel.Revision, selection.Generation, token) == channel.Epoch
            ? result : null;
    }

    public async Task<long?> RecordAsync(NewsSelection selection, NewsChannel channel, NewsDay data, CancellationToken token)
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
        Flight flight;
        bool leader;
        lock (memory.Gate)
        {
            if (settings.CacheEnabled == true && budget.Limit > 0 && memory.Find<NewsDay>(key, true) is { } value)
            {
                Hits++;
                return (T)(object)value;
            }
            leader = !loading.TryGetValue(key, out var pending);
            flight = pending ?? new(stopping);
            if (leader)
            {
                loading.Add(key, flight);
            }
            else
            {
                Waits++;
            }
            flight.Waiters++;
        }
        if (leader)
        {
            using (ExecutionContext.SuppressFlow())
            {
                _ = FillAsync(request, flight);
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

    private async Task FillAsync(Request request, Flight flight)
    {
        var placed = false;
        long reserve = 0;
        var uncached = false;
        var reading = false;
        NewsDay? value = null;
        Exception? failure = null;

        bool TryReserve(long bytes)
        {
            lock (memory.Gate)
            {
                if (settings.CacheEnabled == true && memory.Reserve(budget.Limit, bytes))
                {
                    reserve = bytes;
                    Reservations += bytes;
                    return true;
                }
                return false;
            }
        }

        async Task EnterDirectAsync(CancellationToken token)
        {
            // Large days and pressure fallback share a single lane even with caching disabled.
            await direct.WaitAsync(token);
            uncached = true;
            DirectReads++;
            PeakDirect = Math.Max(PeakDirect, ++ActiveDirect);
        }

        var key = request.Key;
        try
        {
            flight.Stop.CancelAfter(TimeSpan.FromSeconds(settings.OperationSeconds));
            var token = flight.Stop.Token;
            await readers.WaitAsync(token);
            reading = true;
            Interlocked.Increment(ref BlockReads);
            value = await store.ReadDayAsync(request.Revision, request.Epoch, request.Day, TryReserve, EnterDirectAsync, token);
            var weight = value?.Weight ?? 0;
            lock (memory.Gate)
            {
                if (reserve > 0 && value != null && loading.GetValueOrDefault(key) == flight && !flight.Stop.IsCancellationRequested)
                {
                    placed = memory.Commit(key, value, weight, reserve, budget.Limit, true);
                }
            }
        }
        catch (Exception error)
        {
            failure = error;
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
            if (uncached)
            {
                ActiveDirect--;
                direct.Release();
            }
            if (reading)
            {
                readers.Release();
            }
            flight.Stop.Dispose();
        }
        // Publish only after releasing reservations and removing failed work from the join table.
        if (failure is OperationCanceledException)
        {
            flight.Result.TrySetCanceled();
        }
        else if (failure != null)
        {
            flight.Result.TrySetException(failure);
            _ = flight.Result.Task.Exception;
        }
        else
        {
            flight.Result.TrySetResult(value);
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
