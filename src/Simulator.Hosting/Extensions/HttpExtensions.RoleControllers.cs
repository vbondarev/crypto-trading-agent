using System.Reflection;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace Simulator.Hosting.Extensions;

internal static class PresentationExtensions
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

    // Явный список контроллеров исключает обнаружение контроллеров другой роли.
    private sealed class RoleControllers<T> : IApplicationFeatureProvider<ControllerFeature>
    {
        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
        {
            feature.Controllers.Add(typeof(HealthController).GetTypeInfo());
            feature.Controllers.Add(typeof(T).GetTypeInfo());
        }
    }
}
