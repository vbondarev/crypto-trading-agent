namespace Simulator.WebApi;

public static class Program
{
    public static Task Main(string[] args) => Startup.RunAsync(async () =>
    {
        if (args.Any(arg => arg.ToLowerInvariant() is "coordinator" or "import" or "migrate"))
        {
            throw new InvalidSetting("Команда", "используйте отдельное приложение");
        }

        Simulator.Hosting.Extensions.SettingsExtensions.CheckHostInputs(args);
        WebApplicationBuilder builder;
        try
        {
            builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                Args = args,
                WebRootPath = OperatingSystem.IsWindows() ? Path.Combine(AppContext.BaseDirectory, "wwwroot") : null,
            });
        }
        catch (InvalidDataException)
        {
            throw new InvalidSetting("appsettings.json", "ошибка чтения конфигурации хоста");
        }
        builder.ConfigureResearch(WebSettings.AddWebSettings);
        builder.Services.AddResearchLogging();
        builder.Services.AddResearchStorage();
        builder.Services.AddResearchPresentation();
        builder.Services.AddCoordinatorClient();
        builder.Services.AddMarketData();
        builder.Services.AddCandleCache();
        builder.Services.AddResearchProcessing();

        await using var app = builder.Build();
        await Startup.RunLoggedAsync(app, async (journal, token) =>
        {
            await app.Services.PrepareDatabaseAsync(token);
            await app.Services.RequireDirectoryAsync(token);
            ConfigureWeb(app, journal);
            await app.StartAsync(token);
            journal.Write(Operation.ServiceStarted);
            await app.WaitForShutdownAsync(token);
        });
    }, HistoryServices.DatabaseStartupDiagnostic);

    private static void ConfigureWeb(WebApplication app, ResearchJournal journal)
    {
        app.UseResearchNetworkBoundary();
        app.UseResearchAccess();
        app.UseJournal(journal, ResearchLookup.FindAsync);
        app.UseExceptionHandler();
        app.UseLanding();
        app.MapPost("/api/v1/auth/{action}", (string action, HttpContext context, BrowserSessions sessions) =>
            sessions.Exchange(context, action));
        app.MapControllers();
        app.MapResearchProgress();
        app.MapResearchMcp();
    }
}
