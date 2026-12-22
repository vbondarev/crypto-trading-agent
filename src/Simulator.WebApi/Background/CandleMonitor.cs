namespace Simulator.WebApi.Background;

internal sealed class CandleMonitor(CandleCache cache, CandleBudget budget, ResearchJournal log,
    IOptions<CandleCacheOptions> options) : BackgroundService
{
    private readonly int percent = int.TryParse(options.Value.Percent, out var value) ? value : 0;
    private Exception? failure;
    private async Task Sample(CancellationToken token)
    {
        long available = 0;
        failure = null;
        try
        {
            available = await CandleBudget.Available(options.Value.InContainer, token);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or FormatException or IndexOutOfRangeException or OverflowException)
        {
            failure = error;
        }
        budget.Update(available, percent);
        cache.CheckPressure();
    }

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await Sample(cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var meter = new System.Diagnostics.Metrics.Meter("Simulator.Candles.Memory");
        meter.CreateObservableGauge("candles.limit", () => budget.Limit, "By");
        meter.CreateObservableGauge("candles.weight", () => cache.Weight, "By");
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        var enabled = budget.Limit > 0;
        using var operation = log.Start(enabled ? Operation.CacheBudget : Operation.CacheUnavailable,
            root: true, budget: budget.Limit, error: failure);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await Sample(stoppingToken);
                if (enabled != cache.Enabled)
                {
                    enabled = cache.Enabled;
                    log.Write(enabled ? Operation.CacheBudget : Operation.CacheUnavailable, budget: budget.Limit, error: failure);
                }
            }
        }
        finally
        {
            operation.Finish(Operation.CacheMonitorStopped, budget: budget.Limit);
        }
    }
}
