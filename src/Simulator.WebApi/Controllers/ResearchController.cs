using System.Text.Json;
using Microsoft.AspNetCore.Mvc;

namespace Simulator.WebApi.Controllers;

[ApiController]
[Route("api/v1/research")]
internal sealed partial class ResearchController(ResearchService research, IResearchStore store, DeliveryReceipts receipts,
    ResearchJournal journal) : ControllerBase
{
    [HttpGet]
    public IActionResult Overview()
    {
        var owner = HttpContext.Viewer().Owner!;
        var current = store.Latest(owner);
        if (current != null)
        {
            current = current with { Session = null };
            HttpContext.Items[typeof(Research)] = current;
            Response.Headers[JournalExtensions.Header] = current.OriginalTraceId ?? current.Id;
            Response.Headers["X-Delivery"] = receipts.Issue(current, false);
            journal.Write(Operation.HttpSnapshot, current);
        }

        return Ok(new { current, archive = store.Archive(owner).Select(item => item with { Session = null }) });
    }

    [HttpGet("{id}/market")]
    public IActionResult Market(string id, [FromServices] ResearchStore database) =>
        database.Snapshot(id, HttpContext.Viewer().Owner!) is { } json ? Content(json, "application/json") : NotFound();

    [HttpPost("{id}/received")]
    public IActionResult Received(string id, [FromBody] Receipt receipt) =>
        research.Read(id) is { } run && receipts.Confirm(receipt.Ticket, run, receipt.Version, receipt.Signal)
            ? NoContent() : NotFound();

    [HttpGet("{id}")]
    public IActionResult Read(string id) => research.Read(id) is { } run ? Ok(run with { Session = null }) : NotFound();

    [HttpPost]
    public IActionResult Start([FromBody] JsonElement body)
    {
        var errors = new Dictionary<string, string[]>();
        var result = research.Start(Request.Headers["Idempotency-Key"].ToString(), body, errors,
            Response.Headers[JournalExtensions.Header].ToString(), HttpContext.Viewer().Owner, HttpContext.Viewer().Profile);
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
            _ => Accepted($"/api/v1/research/{result.Run!.Id}", result.Run with { Session = null }),
        };
    }

    [HttpPost("{id}/retry")]
    public IActionResult Retry(string id, [FromQuery] long version)
    {
        if (store.Read(id) is not { Active: true, Cancelling: false, Preparation.Retry: true } run ||
            run.Version != version)
        {
            return Conflict();
        }

        return store.Change(run, run with { Preparation = run.Preparation with { Retry = false }, Reason = null })
            is { } saved ? Accepted(saved) : Conflict();
    }

    [HttpPost("{id}/cancel")]
    public IActionResult Cancel(string id) => research.Cancel(id) switch
    {
        null => NotFound(),
        { Active: true } pending => Accepted(pending with { Session = null }),
        var stopped => Ok(stopped with { Session = null }),
    };
}
