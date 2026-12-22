namespace Simulator.Migrator;

internal static class Program
{
    public static Task Main(string[] args) => Startup.RunAsync(async () =>
    {
        var check = args is ["--check-role"];
        if (!check && args.Length != 0)
        {
            throw new InvalidSetting("Команда", "неверный режим запуска");
        }
        var builder = Host.CreateEmptyApplicationBuilder(null);
        builder.ConfigureResearch(MigrationSettings.AddMigrationSettings);
        using var host = builder.Build();
        var token = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        await host.Services.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(token);
        var options = host.Services.GetRequiredService<PostgresOptions>();
        if (check)
        {
            await PostgresConnection.CheckRoleAsync(options, token);
            return;
        }
        await DatabaseAccess.MigrateAsync(await PostgresConnection.CreateAsync(options, token), token);
    });
}
