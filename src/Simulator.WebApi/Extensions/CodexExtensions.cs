namespace Simulator.WebApi.Extensions;

internal static class CodexExtensions
{
    public static IServiceCollection AddCodexRuntime(this IServiceCollection services, CodexOptions options)
    {
        services.AddSingleton(options);
        services.AddSingleton<ProfileDirectory>();
        services.AddHttpClient(string.Empty).ConfigurePrimaryHttpMessageHandler(InternalHandler);
        return services.AddSingleton<ISessions, CodexService>();
    }

    public static Task InitializeCodexAsync(this WebApplication app) =>
        app.Services.GetRequiredService<ISessions>().InitializeAsync();

    public static void AddCoordinatorClient(this IServiceCollection services, CoordinatorOptions options)
    {
        services.AddSingleton<CoordinatorClient>();
        services.AddHttpClient("coordinator", client =>
        {
            client.BaseAddress = options.Address;
            client.Timeout = options.Timeout;
        }).ConfigurePrimaryHttpMessageHandler(InternalHandler);
    }

    private static HttpMessageHandler InternalHandler() =>
        new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
}
