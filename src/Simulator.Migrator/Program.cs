namespace Simulator.Migrator;

internal static class Program
{
    public static Task Main() => Startup.RunAsync(async () =>
    {
        var builder = Host.CreateEmptyApplicationBuilder(null);
        builder.ConfigureResearch(MigrationSettings.AddMigrationSettings);
        using var host = builder.Build();
        var token = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        await host.Services.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(token);
        var options = host.Services.GetRequiredService<PostgresOptions>();
        await DatabaseAccess.MigrateAsync(await PostgresConnection.CreateAsync(options, token), token);
    });
}
