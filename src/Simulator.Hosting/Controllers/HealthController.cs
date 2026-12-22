using Microsoft.AspNetCore.Mvc;

namespace Simulator.Hosting.Controllers;

[ApiController]
[Route("health")]
internal sealed class HealthController : ControllerBase
{
    [HttpGet]
    public IActionResult Get() => Ok();
}
