namespace Simulator.WebApi.Extensions;

internal static class MarketDataExtensions
{
    public static void AddMarketData(this IServiceCollection services, bool simulated, string? postgresSpacePath)
    {
        services.AddHttpClient("bybit", client => client.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        if (simulated)
        {
            services.AddSingleton<IBybitMinutes, SimulatedMinutes>();
        }
        else
        {
            services.AddSingleton<IBybitMinutes, BybitMinutes>();
        }

        services.AddSingleton(sp => new HistoryLoader(
            sp.GetRequiredService<History>(), sp.GetRequiredService<IBybitMinutes>(), postgresSpacePath,
            sp.GetRequiredService<ResearchJournal>()));
        services.AddSingleton<HistoryAccess>();
        services.AddSingleton<MarketSource>();
        services.AddSingleton<MarketMcp>();
    }
}
