namespace Simulator.WebApi;

public static class Program
{
    public static async Task Main(string[] args)
    {
        try
        {
            var builder = WebApplication.CreateBuilder(args);
            var settings = builder.LoadResearchSettings();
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
            builder.Services.AddCodexRuntime();
            var service = builder.Build();
            await service.InitializeCodexAsync();
            service.UseJournal(journal);
            service.UseExceptionHandler();
            service.MapControllers();
            journal.Write(Operation.ServiceStarted);
            await service.RunAsync();
            return;
        }

        if (args is ["measure-storage"])
        {
            await StorageMeasurement.MeasureAsync();
            return;
        }

        builder.Services.AddResearchStorage(settings.StorageSettings(args is ["import"]));
        if (args is ["import"])
        {
            await using var importer = builder.Build();
            await importer.ImportHistoryAsync(Console.In, importer.Lifetime.ApplicationStopping);
            return;
        }

        builder.Services.AddHttpPresentation<ResearchController>();
        builder.Services.AddCoordinatorClient(settings.CoordinatorSettings());
        builder.Services.AddSingleton(settings.WorkerSettings());
        builder.Services.AddResearchProcessing();
        builder.Services.AddSignalR();
        builder.Services.AddSingleton<DeliveryReceipts>();

        var app = builder.Build();
        app.UseResearchNetworkBoundary();
        app.UseJournal(journal);
        app.UseExceptionHandler();
        app.UseLanding();
        app.MapControllers();
        app.MapResearchProgress();
        app.MapResearchMcp();
        journal.Write(Operation.ServiceStarted);
        await app.RunAsync();
    }
}
