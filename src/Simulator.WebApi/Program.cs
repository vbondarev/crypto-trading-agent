namespace Simulator.WebApi;

public static class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Logging.ClearProviders();
        var directory = builder.Configuration["RESEARCH_LOGS"] ?? "/data/logs";
        using var journal = new ResearchJournal(args is ["coordinator"], directory,
            builder.Configuration.GetValue<bool>("RESEARCH_DEBUG"),
            additional: builder.Configuration.GetValue<bool>("RESEARCH_JSON") ? new JsonOutput(directory) : null);
        builder.Services.AddSingleton(journal);
        try
        {
            await RunAsync(builder, args, journal);
        }
        catch (Exception error)
        {
            journal.Write(Operation.ServiceFailed, level: LogEventLevel.Fatal, error: error);
            Environment.ExitCode = 1;
        }
    }

    private static async Task RunAsync(WebApplicationBuilder builder, string[] args, ResearchJournal journal)
    {
        if (args is ["coordinator"])
        {
            builder.Services.AddHttpPresentation<SessionsController>();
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

        builder.Services.AddResearchStorage(builder.Configuration);
        if (args is ["measure-storage"])
        {
            await StorageMeasurement.MeasureAsync();
            return;
        }

        if (args is ["import"])
        {
            await using var importer = builder.Build();
            importer.ImportHistory(Console.In);
            return;
        }

        builder.Services.AddHttpPresentation<ResearchController>();
        builder.Services.AddCoordinatorClient();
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
