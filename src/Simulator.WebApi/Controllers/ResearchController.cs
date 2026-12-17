using System.Text.Json;
using Microsoft.AspNetCore.Mvc;

namespace Simulator.WebApi.Controllers;

[ApiController]
[Route("api/v1/research")]
internal sealed class ResearchController(ResearchService research) : ControllerBase
{
    [HttpGet]
    public IActionResult Overview() => Ok(research.Overview());

    [HttpGet("{id}")]
    public IActionResult Read(string id) => research.Read(id) is { } run ? Ok(run) : NotFound();

    [HttpPost]
    public IActionResult Start([FromBody] JsonElement body)
    {
        var errors = new Dictionary<string, string[]>();
        var result = research.Start(Request.Headers["Idempotency-Key"].ToString(), body, errors);
        return result.Status switch
        {
            422 => UnprocessableEntity(new ValidationProblemDetails(errors) { Status = 422 }),
            409 => Conflict(),
            _ => Accepted($"/api/v1/research/{result.Run!.Id}", result.Run),
        };
    }

    [HttpPost("{id}/cancel")]
    public IActionResult Cancel(string id) => research.Cancel(id) switch
    {
        null => NotFound(),
        { Active: true } pending => Accepted(pending),
        var stopped => Ok(stopped),
    };
}
