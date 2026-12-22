namespace Simulator.WebApi;

public static class Program
{
    public static async Task Main(string[] args)
    {
        try
        {
            var builder = WebApplication.CreateBuilder(args);
            builder.AddResearchSettings(args);
            if (args is ["migrate"])
            {
                await using var migration = builder.Build();
                var database = migration.Services.GetRequiredService<IOptions<PostgresOptions>>().Value;
                await DatabaseAccess.MigrateAsync(await database.ConnectionAsync(true, migration.Lifetime.ApplicationStopping));
                return;
            }

            builder.Services.AddResearchLogging();
            var coordinator = args is ["coordinator"];
            var import = args is ["import"];
            if (coordinator)
            {
                builder.Services.AddHttpPresentation<SessionsController>();
                builder.Services.AddCodexRuntime();
            }
            else
            {
                builder.Services.AddResearchStorage(import);
                if (!import)
                {
                    builder.Services.AddResearchPresentation();
                    builder.Services.AddCoordinatorClient();
                    builder.Services.AddMarketData();
                    builder.Services.AddCandleCache();
                    builder.Services.AddResearchProcessing();
                }
            }

            await using var app = builder.Build();
            var journal = app.Services.GetRequiredService<ResearchJournal>();
            try
            {
                if (!coordinator)
                {
                    var database = app.Services.GetRequiredService<IOptions<PostgresOptions>>().Value;
                    database.ConnectionString = await database.ConnectionAsync(false, app.Lifetime.ApplicationStopping);
                }
                app.Services.ValidateResearchSettings(args);
                if (import)
                {
                    await app.ImportHistoryAsync(Console.In, app.Lifetime.ApplicationStopping);
                    return;
                }

                if (coordinator)
                {
                    await app.InitializeCodexAsync();
                    app.UseJournal(journal);
                    app.UseExceptionHandler();
                    app.MapControllers();
                    app.MapPost("/profiles/{action}", (string action, ProfileDirectory profiles, ProfileKey input, CancellationToken token) =>
                        profiles.Exchange(input.Key, action, token));
                }
                else
                {
                    ConfigureWeb(app, journal);
                }

                await app.StartAsync();
                journal.Write(Operation.ServiceStarted);
                await app.WaitForShutdownAsync();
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

    private static void ConfigureWeb(WebApplication app, ResearchJournal journal)
    {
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
    }
}
