namespace Simulator.WebApi.Extensions;

internal static class CodexExtensions
{
    public static IServiceCollection AddCodexRuntime(this IServiceCollection services)
    {
        services.AddHttpClient();
        return services.AddSingleton<CodexService>();
    }

    public static Task InitializeCodexAsync(this WebApplication app) =>
        app.Services.GetRequiredService<CodexService>().InitializeAsync();

    public static void AddCoordinatorClient(this IServiceCollection services) =>
        services.AddHttpClient("coordinator", client =>
        {
            client.BaseAddress = new Uri("http://coordinator:8080");
            client.Timeout = TimeSpan.FromSeconds(5);
        });
}
