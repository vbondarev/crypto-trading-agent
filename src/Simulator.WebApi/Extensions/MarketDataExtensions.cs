namespace Simulator.WebApi.Extensions;

internal static class MarketDataExtensions
{
    public static void AddMarketData(this IServiceCollection services)
    {
        services.AddHttpClient("bybit", client => client.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddSingleton<IBybitMinutes>(sp => sp.GetRequiredService<IOptions<StorageOptions>>().Value.Simulated
            ? new SimulatedMinutes() : new BybitMinutes(sp.GetRequiredService<IHttpClientFactory>()));

        services.AddSingleton(sp => new HistoryLoader(
            sp.GetRequiredService<History>(), sp.GetRequiredService<IBybitMinutes>(),
            sp.GetRequiredService<IOptions<StorageOptions>>().Value.PostgresSpacePath,
            sp.GetRequiredService<ResearchJournal>()));
        services.AddSingleton<HistoryAccess>();
        services.AddSingleton<MarketSource>();
        services.AddSingleton<MarketMcp>();
    }
}
