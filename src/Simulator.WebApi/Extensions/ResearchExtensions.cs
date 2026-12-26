namespace Simulator.WebApi.Extensions;

internal static class ResearchExtensions
{
    public static void AddResearchStorage(this IServiceCollection services)
    {
        services.AddHistory();
        services.AddSingleton<IInstructions>(sp =>
        {
            var options = sp.GetRequiredService<StorageOptions>();
            return new Instructions(options.Bundle!, options.Archive!);
        });
    }

    public static IServiceCollection AddResearchProcessing(this IServiceCollection services)
    {
        services.AddScoped<ResearchService>();
        services.AddHostedService<ResearchDelivery>();
        return services.AddHostedService<ResearchWorker>();
    }
}
