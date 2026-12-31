namespace Simulator.Coordinator;

public static class Program
{
    public static Task Main(string[] args) => Startup.RunAsync(async () =>
    {
        Simulator.Hosting.Extensions.SettingsExtensions.CheckHostInputs(args);
        WebApplicationBuilder builder;
        try
        {
            builder = WebApplication.CreateBuilder(args);
        }
        catch (InvalidDataException)
        {
            throw new InvalidSetting("appsettings.json", "ошибка чтения конфигурации хоста");
        }
        builder.ConfigureResearch(CoordinatorSettings.AddCoordinatorSettings);
        ObservationChannel.Listen(builder.WebHost);
        builder.Services.AddResearchLogging();
        builder.Services.AddHttpPresentation<SessionsController>();
        builder.Services.AddCodexRuntime();

        await using var app = builder.Build();
        await Startup.RunLoggedAsync(app, async (journal, token) =>
        {
            await app.InitializeCodexAsync();
            app.UseJournal(journal);
            app.UseExceptionHandler();
            app.MapControllers();
            app.MapPost("/profiles/{action}", (string action, ProfileDirectory profiles, ProfileKey input, CancellationToken token) =>
                profiles.Exchange(input.Key, action, token));
            await app.StartAsync(token);
            journal.Write(Operation.ServiceStarted);
            await app.WaitForShutdownAsync(token);
        });
    });
}
