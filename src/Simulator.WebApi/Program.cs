namespace Simulator.WebApi;

public static class Program
{
    public static async Task Main(string[] args)
    {
        try
        {
            var builder = WebApplication.CreateBuilder(args);
            var settings = builder.LoadResearchSettings();
            if (args is ["migrate"])
            {
                await DatabaseAccess.MigrateAsync(await settings.DatabaseConnection(migrate: true));
                return;
            }

            using var journal = builder.AddResearchLogging(settings, args is ["coordinator"]);
            try
            {
                await RunAsync(builder, args, journal, settings);
            }
            catch (Exception error)
            {
                journal.Write(Operation.ServiceFailed, level: LogEventLevel.Fatal, error: error);
                throw;
            }
        }
        catch (InvalidSetting error)
        {
            await Console.Error.WriteLineAsync(error.Message);
            Environment.ExitCode = 1;
        }
        catch (Exception error)
        {
            await Console.Error.WriteLineAsync($"Ошибка запуска приложения ({error.GetType().Name}).");
            Environment.ExitCode = 1;
        }
    }

    private static async Task RunAsync(WebApplicationBuilder builder, string[] args, ResearchJournal journal, IConfiguration settings)
    {
        var simulated = settings["CODEX_SIMULATION"] == "1";
        if (args is ["coordinator"])
        {
            builder.Services.AddHttpPresentation<SessionsController>();
            builder.Services.AddCodexRuntime(settings.CodexSettings(simulated));
            var service = builder.Build();
            await service.InitializeCodexAsync();
            service.UseJournal(journal);
            service.UseExceptionHandler();
            service.MapControllers();
            service.MapPost("/profiles/{action}", (string action, ProfileDirectory profiles, ProfileKey input, CancellationToken token) =>
                profiles.Exchange(input.Key, action, token));
            journal.Write(Operation.ServiceStarted);
            await service.RunAsync();
            return;
        }

        var storage = settings.StorageSettings(args is ["import"]);
        builder.Services.AddResearchStorage(storage, await settings.DatabaseConnection());
        if (args is ["import"])
        {
            await using var importer = builder.Build();
            await importer.ImportHistoryAsync(Console.In, importer.Lifetime.ApplicationStopping);
            return;
        }

        builder.Services.AddResearchPresentation(simulated);
        builder.Services.AddCoordinatorClient(settings.CoordinatorSettings());
        builder.Services.AddMarketData(simulated, settings["POSTGRES_SPACE_PATH"]);
        builder.Services.AddCandleCacheSettings(settings);
        builder.Services.AddResearchProcessing(settings.WorkerSettings());

        var app = builder.Build();
        app.UseResearchNetworkBoundary();
        app.UseResearchAccess();
        app.UseJournal(journal);
        app.UseExceptionHandler();
        app.UseLanding();
        app.MapPost("/api/v1/auth/{action}", (string action, HttpContext context, BrowserSessions sessions) =>
            sessions.Exchange(context, action));
        app.MapControllers();
        app.MapResearchProgress();
        app.MapResearchMcp();
        journal.Write(Operation.ServiceStarted);
        await app.RunAsync();
    }
}
