using Microsoft.AspNetCore.Mvc;

namespace Simulator.WebApi.Controllers;

internal sealed partial class ResearchController
{
    [HttpGet("{id}/technical")]
    public async Task<IActionResult> Technical(string id, [FromServices] IResearchReports database,
        [FromServices] StructureOptions options, CancellationToken token)
    {
        if (await TechnicalArchive.Ready(id, HttpContext.Viewer().Owner!, database, token) is not { } digest ||
            await database.Technical(id, digest, token) is not { } json)
        {
            return NotFound();
        }
        var result = TechnicalReport.Decode(json);
        return Ok(new { result, labels = result.Structure.Configuration == options.Fingerprint ? options : null });
    }

    [HttpPost("{id}/technical/grant")]
    public async Task<IActionResult> Grant(string id, [FromServices] IResearchReports database,
        [FromServices] TechnicalArchive archive, CancellationToken token)
    {
        var owner = HttpContext.Viewer().Owner!;
        return await TechnicalArchive.Ready(id, owner, database, token) is { } digest
            ? Ok(new TechnicalArchive.Grant(archive.Issue(owner, id, digest))) : NotFound();
    }
}
