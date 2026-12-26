using Microsoft.AspNetCore.SignalR;

namespace Simulator.WebApi.Background;

internal sealed class ResearchDelivery(BrowserSessions sessions, ScopedOperation<IResearchFeed> operations,
    IHubContext<ResearchHub> hub, ResearchJournal log, DeliveryReceipts receipts, ResearchWorkerOptions options) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var delivery = new Dictionary<string, Task<long>>(StringComparer.Ordinal);
        long? baseline = null;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                using var span = log.Begin(Operation.Poll);
                try
                {
                    // При подключении клиент получает последний снимок от SignalR.
                    // Фиксируем границу рассылки до чтения списка подключённых владельцев.
                    var committed = await operations.Run(store => store.LatestVersion(stoppingToken));
                    var owners = sessions.Owners();
                    foreach (var (owner, previous) in delivery.ToArray())
                    {
                        if (previous.IsCompleted && !owners.Contains(owner))
                        {
                            delivery.Remove(owner);
                        }
                    }
                    foreach (var owner in owners)
                    {
                        if (delivery.TryGetValue(owner, out var last) && !last.IsCompleted)
                        {
                            continue;
                        }
                        var after = last == null ? baseline ?? committed : await last;
                        if (after < committed)
                        {
                            delivery[owner] = Send(owner, after, committed, stoppingToken);
                        }
                    }

                    baseline = committed;
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    log.Write(Operation.Retry, level: LogEventLevel.Warning, error: ex);
                }

                await Task.Delay(options.Poll, stoppingToken);
            }
        }
        finally
        {
            await Task.WhenAll(delivery.Values);
        }
    }

    private async Task<long> Send(string owner, long after, long committed, CancellationToken token)
    {
        using var span = log.Begin(Operation.Poll);
        try
        {
            var changes = await operations.Run(store => store.Changes(after, owner, token));
            if (changes.Count == 0)
            {
                return committed;
            }

            foreach (var change in changes)
            {
                var groups = sessions.Groups(owner);
                if (groups.Length == 0)
                {
                    break;
                }

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                await receipts.SendAsync(hub.Clients.Groups(groups), change, timeout.Token);
                after = change.Version;
            }
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                log.Write(Operation.Retry, level: LogEventLevel.Warning, error: ex);
            }
        }
        return after;
    }
}
