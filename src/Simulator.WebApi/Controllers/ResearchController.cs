using System.Text.Json;
using Microsoft.AspNetCore.Mvc;

namespace Simulator.WebApi.Controllers;

[ApiController]
[Route("api/v1/research")]
internal sealed partial class ResearchController(ResearchService research, IResearchStore store, DeliveryReceipts receipts,
    ResearchJournal journal) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Overview()
    {
        var owner = HttpContext.Viewer().Owner!;
        var current = await store.Latest(owner, HttpContext.RequestAborted);
        if (current != null)
        {
            current = current.Snapshot();
            HttpContext.Items[typeof(Research)] = current;
            Response.Headers[JournalExtensions.Header] = current.OriginalTraceId ?? current.Id;
            Response.Headers["X-Delivery"] = receipts.Issue(current, false);
            journal.Write(Operation.HttpSnapshot, current);
        }

        return Ok(new { current, archive = (await store.Archive(owner, HttpContext.RequestAborted)).Select(item => item.Snapshot()) });
    }

    [HttpGet("strategies")]
    public async Task<IActionResult> Strategies([FromServices] Simulator.Application.Studies.StrategySearch.IStrategyRegistry registry) =>
        Ok(await registry.ArchiveAsync(HttpContext.Viewer().Owner!, HttpContext.RequestAborted));

    [HttpGet("{id}/market")]
    public async Task<IActionResult> Market(string id, [FromServices] IResearchReports database) =>
        await database.Snapshot(id, HttpContext.Viewer().Owner!, HttpContext.RequestAborted) is { } json ? Content(json, "application/json") : NotFound();

    [HttpGet("{id}/events")]
    public async Task<IActionResult> Events(string id, [FromServices] IResearchReports database,
        [FromServices] IResearchNews researchNews)
    {
        var token = HttpContext.RequestAborted;
        if (await database.Snapshot(id, HttpContext.Viewer().Owner!, token) == null ||
            await researchNews.News(id, token) is not { IsIntact: true } row)
        {
            return NotFound();
        }
        var run = await database.Read(id, token);
        var report = row.ReadReport();
        if (run?.NewsDigest != MarketMcp.Fingerprint(report))
        {
            return NotFound();
        }
        var body = System.Text.Json.Nodes.JsonNode.Parse(row.Report)!.AsObject();
        body["explanation"] = run.NewsConclusion;
        return Ok(body);
    }

    [HttpPost("{id}/received")]
    public async Task<IActionResult> Received(string id, [FromBody] Receipt receipt) =>
        await research.Read(id, HttpContext.RequestAborted) is { } run && receipts.Confirm(receipt.Ticket, run, receipt.Version, receipt.Signal)
            ? NoContent() : NotFound();

    [HttpGet("{id}")]
    public async Task<IActionResult> Read(string id) => await research.Read(id, HttpContext.RequestAborted) is { } run ? Ok(run.Snapshot()) : NotFound();

    [HttpPost]
    public async Task<IActionResult> Start([FromBody] JsonElement body)
    {
        var errors = new Dictionary<string, string[]>();
        var result = await research.Start(Request.Headers["Idempotency-Key"].ToString(), body, errors,
            Response.Headers[JournalExtensions.Header].ToString(), HttpContext.Viewer().Owner, HttpContext.Viewer().Profile, HttpContext.RequestAborted);
        if (result.Status == 422)
        {
            journal.Write(errors.ContainsKey("key") ? Operation.InvalidRequestKey : Operation.InvalidConditions,
                level: LogEventLevel.Warning, original: Response.Headers[JournalExtensions.Header].ToString());
        }
        else if (result.Run is { } run)
        {
            HttpContext.Items[typeof(Research)] = run;
            Response.Headers[JournalExtensions.Header] = run.OriginalTraceId ?? run.Id;
            journal.Write(Operation.Accepted, run);
        }

        return result.Status switch
        {
            422 => UnprocessableEntity(new ValidationProblemDetails(errors) { Status = 422 }),
            409 => Conflict(),
            _ => Accepted($"/api/v1/research/{result.Run!.Id}", result.Run.Snapshot()),
        };
    }

    [HttpPost("{id}/retry")]
    public async Task<IActionResult> Retry(string id, [FromQuery] long version)
    {
        if (await store.Read(id, HttpContext.RequestAborted) is not { Active: true, Cancelling: false, Preparation.Retry: true } run ||
            run.Version != version)
        {
            return Conflict();
        }

        return await store.Change(run, run with { Preparation = run.Preparation with { Retry = false }, Reason = null }, HttpContext.RequestAborted)
            is { } saved ? Accepted(saved) : Conflict();
    }

    [HttpPost("{id}/cancel")]
    public async Task<IActionResult> Cancel(string id) => (await research.Cancel(id, HttpContext.RequestAborted)) switch
    {
        null => NotFound(),
        { Active: true } pending => Accepted(pending.Snapshot()),
        var stopped => Ok(stopped.Snapshot()),
    };
}
