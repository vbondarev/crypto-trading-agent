using System.Reflection;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace Simulator.WebApi.Extensions;

internal static partial class HttpExtensions
{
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
