namespace Simulator.WebApi.Extensions;

internal static class ResearchExtensions
{
    public static IServiceCollection AddResearchStorage(this IServiceCollection services, StorageOptions options, string connection)
    {
        services.AddSingleton(options);
        services.AddSingleton(_ => new ResearchStore(connection));
        if (options.Bundle != null && options.Archive != null)
        {
            services.AddSingleton<IResearchFeed>(sp => sp.GetRequiredService<ResearchStore>());
            services.AddSingleton<IResearchJournal>(sp => sp.GetRequiredService<ResearchStore>());
            services.AddSingleton<IResearchStore>(sp => sp.GetRequiredService<ResearchStore>());
            services.AddSingleton<IHistoryReader>(sp => sp.GetRequiredService<History>());
            services.AddSingleton<IInstructions>(new Instructions(options.Bundle, options.Archive));
        }

        return services.AddSingleton<History>();
    }

    public static IServiceCollection AddResearchProcessing(this IServiceCollection services, ResearchWorkerOptions options)
    {
        services.AddSingleton(options);
        services.AddSingleton<ResearchService>();
        services.AddHostedService<ResearchDelivery>();
        return services.AddHostedService<ResearchWorker>();
    }

    public static async Task ImportHistoryAsync(this WebApplication app, TextReader input, CancellationToken token)
    {
        var history = app.Services.GetRequiredService<History>();
        var batch = new List<string>(250);
        while (await input.ReadLineAsync(token) is { } line)
        {
            batch.Add(line);
            if (batch.Count == 250)
            {
                await history.ImportAsync(batch, token);
                batch.Clear();
            }
        }

        if (batch.Count != 0)
        {
            await history.ImportAsync(batch, token);
        }
    }
}
