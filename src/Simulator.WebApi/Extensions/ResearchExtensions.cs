namespace Simulator.WebApi.Extensions;

internal static class ResearchExtensions
{
    public static IServiceCollection AddResearchStorage(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton(_ => new ResearchStore(config["RESEARCH_HOME"] ?? "/data"));
        services.AddSingleton(new Instructions(config["BUNDLE"] ?? "/app/bundle.json", config["ARCHIVE"] ?? "/archive"));
        return services.AddSingleton<History>();
    }

    public static IServiceCollection AddResearchProcessing(this IServiceCollection services)
    {
        services.AddSingleton<ResearchService>();
        return services.AddHostedService<ResearchWorker>();
    }

    public static void ImportHistory(this WebApplication app, TextReader input)
    {
        app.Services.GetRequiredService<History>().Import(ReadLines());
        IEnumerable<string> ReadLines()
        {
            while (input.ReadLine() is { } line)
            {
                yield return line;
            }
        }
    }
}
