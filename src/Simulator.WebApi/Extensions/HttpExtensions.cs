namespace Simulator.WebApi.Extensions;

internal static partial class HttpExtensions
{
    public static void AddResearchPresentation(this IServiceCollection services)
    {
        services.AddHttpPresentation<ResearchController>();
        services.AddSingleton(sp => new BrowserSessions(sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<IOptions<StorageOptions>>().Value.Simulated));
        services.AddSignalR();
        services.AddSingleton<DeliveryReceipts>();
    }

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

    internal static BrowserSession Viewer(this HttpContext context) => (BrowserSession)context.Items[typeof(BrowserSession)]!;

    public static void UseResearchAccess(this WebApplication app) =>
        app.Use(async (context, next) =>
        {
            var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText?.TrimStart('/');
            if (route?.StartsWith("api/v1/research", StringComparison.OrdinalIgnoreCase) == true ||
                context.Request.Path.StartsWithSegments("/updates"))
            {
                context.Response.Headers.CacheControl = "no-store";
                var session = context.RequestServices.GetRequiredService<BrowserSessions>().Read(context);
                if (session == null || (context.Request.Headers.TryGetValue("X-Research-Attempt", out var attempt) &&
                    (!Guid.TryParse(attempt, out var expected) || session.Attempt != expected)))
                {
                    context.Response.StatusCode = 401;
                    return;
                }

                if (context.Request.RouteValues["id"] is string id &&
                    (await context.RequestServices.GetRequiredService<IResearchStore>().Access(id, context.RequestAborted))?.Owner != session.Owner)
                {
                    context.Response.StatusCode = 404;
                    return;
                }

                context.Items[typeof(BrowserSession)] = session;
            }

            await next();
        });

    public static void UseLanding(this WebApplication app)
    {
        app.UseDefaultFiles();
        app.UseWhen(context => context.Request.Path.Value is "/index.html" or "/site.css" or "/demo.js" or "/research.js",
            assets => assets.UseStaticFiles());
    }

    public static void MapResearchProgress(this WebApplication app) => app.MapHub<ResearchHub>("/updates");

    public static void MapResearchMcp(this WebApplication app) =>
        app.MapPost("/mcp/{id}/{generation:int}/{session}", ResearchMcp.Invoke);
}
