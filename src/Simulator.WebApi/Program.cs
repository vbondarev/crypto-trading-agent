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
            Console.Error.WriteLine(error.Message);
            Environment.ExitCode = 1;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Ошибка запуска приложения ({error.GetType().Name}).");
            Environment.ExitCode = 1;
        }
    }

    private static async Task RunAsync(WebApplicationBuilder builder, string[] args, ResearchJournal journal, IConfiguration settings)
    {
        if (args is ["coordinator"])
        {
            builder.Services.AddHttpPresentation<SessionsController>();
            builder.Services.AddSingleton(settings.CodexSettings());
            builder.Services.AddSingleton<ProfileDirectory>();
            builder.Services.AddCodexRuntime();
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
        builder.Services.AddSingleton(storage);
        builder.Services.AddResearchStorage(storage, await settings.DatabaseConnection());
        if (args is ["import"])
        {
            await using var importer = builder.Build();
            await importer.ImportHistoryAsync(Console.In, importer.Lifetime.ApplicationStopping);
            return;
        }

        builder.Services.AddHttpPresentation<ResearchController>();
        builder.Services.AddCoordinatorClient(settings.CoordinatorSettings());
        builder.Services.AddSingleton(settings.WorkerSettings());
        builder.Services.AddHttpClient("bybit", client => client.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        if (Environment.GetEnvironmentVariable("CODEX_SIMULATION") == "1")
        {
            builder.Services.AddSingleton<IBybitMinutes, SimulatedMinutes>();
        }
        else
        {
            builder.Services.AddSingleton<IBybitMinutes, BybitMinutes>();
        }
        builder.Services.AddSingleton<HistoryLoader>();
        builder.Services.AddSingleton<HistoryAccess>();
        builder.Services.AddSingleton<MarketSource>();
        builder.Services.AddSingleton<MarketMcp>();
        builder.Services.AddResearchProcessing();
        builder.Services.AddSingleton<BrowserSessions>();
        builder.Services.AddSignalR();
        builder.Services.AddSingleton<DeliveryReceipts>();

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
