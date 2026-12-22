namespace Simulator.WebApi.Extensions;

internal static class ResearchExtensions
{
    public static void AddResearchStorage(this IServiceCollection services)
    {
        services.AddHistory();
        services.AddSingleton<IResearchFeed>(sp => sp.GetRequiredService<ResearchStore>());
        services.AddSingleton<IResearchJournal>(sp => sp.GetRequiredService<ResearchStore>());
        services.AddSingleton<IResearchStore>(sp => sp.GetRequiredService<ResearchStore>());
        services.AddSingleton<IHistoryReader>(sp => sp.GetRequiredService<History>());
        services.AddSingleton<IInstructions>(sp =>
        {
            var options = sp.GetRequiredService<StorageOptions>();
            return new Instructions(options.Bundle!, options.Archive!);
        });
    }

    public static IServiceCollection AddResearchProcessing(this IServiceCollection services)
    {
        services.AddSingleton<ResearchService>();
        services.AddHostedService<ResearchDelivery>();
        return services.AddHostedService<ResearchWorker>();
    }
}
