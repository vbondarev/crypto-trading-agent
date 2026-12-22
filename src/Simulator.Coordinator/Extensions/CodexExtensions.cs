namespace Simulator.Coordinator.Extensions;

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

    private static HttpMessageHandler InternalHandler() =>
        new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
}
