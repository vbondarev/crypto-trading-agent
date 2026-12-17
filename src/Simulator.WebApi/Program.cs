namespace Simulator.WebApi;

public static class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        if (args is ["coordinator"])
        {
            builder.Services.AddHttpPresentation<SessionsController>();
            builder.Services.AddCodexRuntime();
            var service = builder.Build();
            await service.InitializeCodexAsync();
            service.UseExceptionHandler();
            service.MapControllers();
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

        var app = builder.Build();
        app.UseExceptionHandler();
        app.UseResearchNetworkBoundary();
        app.UseLanding();
        app.MapControllers();
        app.MapResearchProgress();
        app.MapResearchMcp();
        await app.RunAsync();
    }
}
