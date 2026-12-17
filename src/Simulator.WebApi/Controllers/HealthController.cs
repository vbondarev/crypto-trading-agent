using Microsoft.AspNetCore.Mvc;

namespace Simulator.WebApi.Controllers;

[ApiController]
[Route("health")]
internal sealed class HealthController : ControllerBase
{
    [HttpGet]
    public IActionResult Get() => Ok();
}
