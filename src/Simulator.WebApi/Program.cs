namespace Simulator.WebApi;

public static class Program
{
    public static async Task Main(string[] args)
    {
        try
        {
            var builder = WebApplication.CreateBuilder(args);
            builder.LoadResearchSettings();
            using var journal = builder.AddResearchLogging(args is ["coordinator"]);
            try
            {
                await RunAsync(builder, args, journal);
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

    private static async Task RunAsync(WebApplicationBuilder builder, string[] args, ResearchJournal journal)
    {
        if (args is ["coordinator"])
        {
            builder.Services.AddHttpPresentation<SessionsController>();
            builder.Services.AddSingleton(builder.Configuration.CodexSettings());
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

        builder.Services.AddResearchStorage(builder.Configuration.StorageSettings(args is ["import"]));
        if (args is ["import"])
        {
            await using var importer = builder.Build();
            await importer.ImportHistoryAsync(Console.In, importer.Lifetime.ApplicationStopping);
            return;
        }

        builder.Services.AddHttpPresentation<ResearchController>();
        builder.Services.AddCoordinatorClient(builder.Configuration.CoordinatorSettings());
        builder.Services.AddSingleton(builder.Configuration.WorkerSettings());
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
