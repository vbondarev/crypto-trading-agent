namespace Simulator.Importer.Extensions;

internal static class ImportSettings
{
    internal static void AddImportSettings(this IServiceCollection services, IConfiguration settings, IConfiguration environment)
    {
        services.AddJournalOptions(settings, environment, "importer");
        services.AddPostgresOptions(settings, "Application");
        services.AddStorageOptions(settings, environment, web: false);
    }
}
