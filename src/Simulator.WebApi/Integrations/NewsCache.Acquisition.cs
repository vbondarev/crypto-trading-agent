namespace Simulator.WebApi.Integrations;

internal sealed partial class NewsCache
{
    private sealed class Acquisition(long from, long until, CancellationToken stopping)
    {
        internal long From { get; } = from;
        internal long Until { get; } = until;
        internal CancellationTokenSource Stop { get; } = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        internal TaskCompletionSource<Publication.Coverage> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Readers;
    }

    private readonly Dictionary<Guid, Acquisition> fetching = [];
    private readonly SemaphoreSlim publishers = new(settings.Parallelism);
    internal long Joined;

    internal async Task<Publication.Coverage> AcquireAsync(NewsSelection selection, NewsChannel channel, long from, long until,
        Func<NewsSelection, NewsChannel, long, long, CancellationToken, Task<Publication.Coverage>> fetch, CancellationToken token)
    {
        if (!selection.Channels.Contains(channel))
        {
            throw new ArgumentException("Канал вне выбора.");
        }

        while (true)
        {
            token.ThrowIfCancellationRequested();
            Acquisition work;
            bool leader;
            lock (fetching)
            {
                leader = !fetching.TryGetValue(channel.Revision, out var pending);
                work = pending ?? new(from, until, stopping);
                if (leader)
                {
                    fetching.Add(channel.Revision, work);
                }
                else
                {
                    Joined++;
                }
                work.Readers++;
            }
            if (leader)
            {
                using (ExecutionContext.SuppressFlow())
                {
                    _ = FetchAsync(work, selection with { Channels = [channel] }, channel, fetch);
                }
            }
            try
            {
                var result = await work.Result.Task.WaitAsync(token);
                if (work.From == from && work.Until == until)
                {
                    return await CurrentAsync(selection, channel, token) ? result : new(channel.Id, "Требуется обновить выбор");
                }
                // Another range finished. The next leader checks committed coverage before fetching any remainder.
            }
            finally
            {
                var cancel = false;
                lock (fetching)
                {
                    if (--work.Readers == 0 && !work.Result.Task.IsCompleted)
                    {
                        if (fetching.GetValueOrDefault(channel.Revision) == work)
                        {
                            fetching.Remove(channel.Revision);
                        }
                        cancel = true;
                    }
                }
                if (cancel)
                {
                    try { await work.Stop.CancelAsync(); }
                    catch (ObjectDisposedException) { /* Already completed. */ }
                }
            }
        }
    }

    private async Task FetchAsync(Acquisition work, NewsSelection selection, NewsChannel channel,
        Func<NewsSelection, NewsChannel, long, long, CancellationToken, Task<Publication.Coverage>> fetch)
    {
        try
        {
            work.Stop.CancelAfter(TimeSpan.FromSeconds(settings.OperationSeconds));
            var token = work.Stop.Token;
            await publishers.WaitAsync(token);
            try
            {
                if (await store.NewsEpochAsync(channel.Revision, selection.Generation, token) is not { } epoch)
                {
                    work.Result.TrySetResult(new(channel.Id, "Требуется обновить выбор"));
                    return;
                }
                var latest = channel with { Epoch = epoch };
                var report = await fetch(selection with { Channels = [latest] }, latest, work.From, work.Until, token);
                work.Result.TrySetResult(report);
            }
            finally
            {
                publishers.Release();
            }
        }
        catch (OperationCanceledException)
        {
            work.Result.TrySetCanceled();
        }
        catch (Exception error)
        {
            work.Result.TrySetException(error);
            _ = work.Result.Task.Exception;
        }
        finally
        {
            lock (fetching)
            {
                if (fetching.GetValueOrDefault(channel.Revision) == work)
                {
                    fetching.Remove(channel.Revision);
                }
            }
            work.Stop.Dispose();
        }
    }
}
