namespace Simulator.Importer;

internal static class Program
{
    public static Task Main() => Startup.RunAsync(async () =>
    {
        var builder = Host.CreateEmptyApplicationBuilder(null);
        builder.ConfigureResearch(ImportSettings.AddImportSettings);
        builder.Services.AddResearchLogging();
        builder.Services.AddHistory();
        using var host = builder.Build();
        await Startup.RunLoggedAsync(host, async (_, token) =>
        {
            await host.Services.PrepareDatabaseAsync(token);
            await HistoryImport.ImportHistoryAsync(host.Services.GetRequiredService<History>(), Console.In, token);
        });
    });
}
