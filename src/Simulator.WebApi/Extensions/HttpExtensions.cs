using System.Reflection;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace Simulator.WebApi.Extensions;

internal static class HttpExtensions
{
    public static void AddHttpPresentation<TController>(this IServiceCollection services)
    {
        services.AddProblemDetails();
        services.AddControllers().ConfigureApplicationPartManager(manager =>
        {
            manager.FeatureProviders.Clear();
            manager.FeatureProviders.Add(new RoleControllers<TController>());
        });
    }

    public static void UseResearchNetworkBoundary(this WebApplication app) =>
        app.Use(async (context, next) =>
        {
            var request = context.Request;
            var internalPort = context.Connection.LocalPort == 8081;
            if (internalPort != request.Path.StartsWithSegments("/mcp") ||
                (!internalPort && (request.Host.Host is not ("localhost" or "127.0.0.1" or "[::1]") ||
                    (request.Headers.Origin.Count > 0 && request.Headers.Origin != $"{request.Scheme}://{request.Host}") ||
                    request.Headers["Sec-Fetch-Site"] == "cross-site")))
            {
                context.Response.StatusCode = 404;
                return;
            }

            await next();
        });

    public static void UseLanding(this WebApplication app)
    {
        app.UseDefaultFiles();
        app.UseStaticFiles();
    }

    public static void MapResearchProgress(this WebApplication app) => app.MapHub<ResearchHub>("/updates");

    public static void MapResearchMcp(this WebApplication app) =>
        app.MapPost("/mcp/{id}/{generation:int}/{session}", ResearchMcp.Invoke);

    // Explicit allowlist prevents either host from discovering the other role's controllers.
    private sealed class RoleControllers<T> : IApplicationFeatureProvider<ControllerFeature>
    {
        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
        {
            feature.Controllers.Add(typeof(HealthController).GetTypeInfo());
            feature.Controllers.Add(typeof(T).GetTypeInfo());
        }
    }
}
