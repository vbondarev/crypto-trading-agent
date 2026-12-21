namespace Simulator.WebApi.Extensions;

internal static class CandleCacheSettingsExtensions
{
    internal static IServiceCollection AddCandleCacheSettings(this IServiceCollection services, IConfiguration configuration) =>
        services.Configure<CandleCacheOptions>(configuration.GetSection("CandleCache"));
}
