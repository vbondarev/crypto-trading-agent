namespace Simulator.Importer;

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
        builder.ConfigureResearch(ImportSettings.AddImportSettings);
        builder.Services.AddResearchLogging();
        builder.Services.AddHistory();
        using var host = builder.Build();
        await Startup.RunLoggedAsync(host, async (_, token) =>
        {
            if (check)
            {
                await Simulator.DatabaseHosting.Integrations.PostgresConnection.CheckRoleAsync(
                    host.Services.GetRequiredService<Simulator.DatabaseHosting.Configuration.PostgresOptions>(), token);
                return;
            }
            await host.Services.PrepareDatabaseAsync(token);
            await host.Services.RequireDirectoryAsync(token);
            await host.Services.GetRequiredService<HistoryImporter>().ImportAsync(Console.In, token);
        });
    }, HistoryServices.DatabaseStartupDiagnostic);
}
