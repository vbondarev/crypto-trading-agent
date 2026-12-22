namespace Simulator.WebApi.Extensions;

internal static class CoordinatorExtensions
{
    public static void AddCoordinatorClient(this IServiceCollection services)
    {
        services.AddSingleton<CoordinatorClient>();
        services.AddHttpClient("coordinator", (sp, client) =>
        {
            var options = sp.GetRequiredService<CoordinatorOptions>();
            client.BaseAddress = options.Endpoint;
            client.Timeout = options.Timeout;
        }).ConfigurePrimaryHttpMessageHandler(InternalHandler);
    }

    private static HttpMessageHandler InternalHandler() =>
        new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
}
