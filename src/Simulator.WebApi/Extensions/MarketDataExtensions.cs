namespace Simulator.WebApi.Extensions;

internal static class MarketDataExtensions
{
    internal static void AddCandleCache(this IServiceCollection services)
    {
        services.AddSingleton<CandleBudget>();
        services.AddSingleton(sp => new CandleCache(sp.GetRequiredService<CandleBudget>(),
            sp.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping, sp.GetRequiredService<ResearchJournal>()));
        services.AddSingleton<ICandleCache>(sp => sp.GetRequiredService<CandleCache>());
        services.AddHostedService<CandleMonitor>();
        services.AddHostedService<CandleWarmup>();
    }

    public static void AddMarketData(this IServiceCollection services)
    {
        services.AddHttpClient("bybit", client => client.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddSingleton<IBybitMinutes>(sp => sp.GetRequiredService<StorageOptions>().Simulated
            ? new SimulatedMinutes() : new BybitMinutes(sp.GetRequiredService<IHttpClientFactory>()));

        services.AddSingleton(sp => new HistoryLoader(
            sp.GetRequiredService<History>(), sp.GetRequiredService<IBybitMinutes>(),
            sp.GetRequiredService<StorageOptions>().PostgresSpacePath,
            sp.GetRequiredService<ResearchJournal>()));
        services.AddSingleton<HistoryAccess>();
        services.AddSingleton<MarketSource>();
        services.AddHttpClient("news", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(5);
            client.MaxResponseContentBufferSize = 4 * 1024 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(NewsTransport.Handler);
        services.AddSingleton(sp => new NewsSource(sp.GetRequiredService<StorageOptions>().Simulated ? null : sp.GetRequiredService<IHttpClientFactory>()));
        services.AddSingleton<MarketMcp>();
    }
}
