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
        if (await database.Read(id, token) is { ApiVersion: ResearchContract.ApiVersion } run)
        {
            var statistics = TechnicalArchive.Statistics(run);
            return statistics == null ? NotFound() : Ok(new { result, labels = result.Structure.Configuration == options.Fingerprint ? options : null, statistics });
        }
        // Не добавлять поля более поздних версий в исторические данные.
        var original = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(json);
        return Ok(new { result = original, labels = result.Structure.Configuration == options.Fingerprint ? options : null });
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
