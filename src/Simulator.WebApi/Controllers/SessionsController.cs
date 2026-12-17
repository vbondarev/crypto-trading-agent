using Microsoft.AspNetCore.Mvc;

namespace Simulator.WebApi.Controllers;

[ApiController]
[Route("sessions/{id}/{generation:int}/{session}")]
internal sealed class SessionsController(CodexService sessions) : ControllerBase
{
    [HttpGet]
    public Task<IResult> Status(string id, int generation, string session, bool confirmed = false) =>
        sessions.Handle(id, generation, session, null, false, confirmed);

    [HttpPost]
    public Task<IResult> Start(string id, int generation, string session, [FromBody] Launch input) =>
        sessions.Handle(id, generation, session, input, false);

    [HttpDelete]
    public Task<IResult> Stop(string id, int generation, string session) =>
        sessions.Handle(id, generation, session, null, true);
}
