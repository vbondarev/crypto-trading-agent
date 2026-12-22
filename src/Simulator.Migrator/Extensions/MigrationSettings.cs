namespace Simulator.Migrator.Extensions;

internal static class MigrationSettings
{
    internal static void AddMigrationSettings(this IServiceCollection services, IConfiguration settings, IConfiguration environment)
    {
        services.AddPostgresOptions(settings, "Migrations");
    }
}
