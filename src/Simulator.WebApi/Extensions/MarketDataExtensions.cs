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
            sp.GetRequiredService<CandleReader>(), sp.GetRequiredService<HistoryPreparation>(),
            sp.GetRequiredService<ScopedReservations>(), sp.GetRequiredService<IBybitMinutes>(),
            sp.GetRequiredService<StorageOptions>().PostgresSpacePath,
            sp.GetRequiredService<ResearchJournal>()));
        services.AddSingleton<HistoryQueries>();
        services.AddScoped<HistoryAccess>();
        services.AddSingleton(sp => new MarketSource(sp.GetRequiredService<IBybitMinutes>(),
            sp.GetRequiredService<MarketOperations>(), sp.GetRequiredService<CandleReader>(),
            sp.GetRequiredService<HistoryLoader>()));
        services.AddHttpClient("news", (sp, client) =>
        {
            var options = sp.GetRequiredService<NewsOptions>();
            client.Timeout = TimeSpan.FromSeconds(options.RequestSeconds);
            client.MaxResponseContentBufferSize = options.ResponseBytes;
        }).RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(NewsTransport.Handler);
        services.AddSingleton(sp => new NewsSource(sp.GetRequiredService<StorageOptions>().Simulated ? null : sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<NewsOptions>(), sp.GetRequiredService<INewsArchive>(), sp.GetRequiredService<PostgresOptions>()));
        services.AddSingleton<INewsArchive>(sp => new NewsCache(sp.GetRequiredService<NewsOperations>(), sp.GetRequiredService<CandleBudget>(),
            sp.GetRequiredService<NewsOptions>(), sp.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping));
        services.AddScoped<MarketMcp>();
    }
}
