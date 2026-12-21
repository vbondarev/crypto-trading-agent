namespace Simulator.WebApi.Extensions;

internal static class CodexExtensions
{
    public static IServiceCollection AddCodexRuntime(this IServiceCollection services)
    {
        services.AddSingleton<ProfileDirectory>();
        services.AddHttpClient(string.Empty).ConfigurePrimaryHttpMessageHandler(InternalHandler);
        return services.AddSingleton<ISessions, CodexService>();
    }

    public static Task InitializeCodexAsync(this WebApplication app) =>
        app.Services.GetRequiredService<ISessions>().InitializeAsync();

    public static void AddCoordinatorClient(this IServiceCollection services)
    {
        services.AddSingleton<CoordinatorClient>();
        services.AddHttpClient("coordinator", (sp, client) =>
        {
            var options = sp.GetRequiredService<IOptions<CoordinatorOptions>>().Value;
            client.BaseAddress = options.Endpoint;
            client.Timeout = options.Timeout;
        }).ConfigurePrimaryHttpMessageHandler(InternalHandler);
    }

    private static HttpMessageHandler InternalHandler() =>
        new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
}
