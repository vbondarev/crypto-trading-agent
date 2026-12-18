using System.Text.Json;
using Microsoft.AspNetCore.Mvc;

namespace Simulator.WebApi.Controllers;

[ApiController]
[Route("api/v1/research")]
internal sealed class ResearchController(ResearchService research, ResearchStore store, DeliveryReceipts receipts,
    ResearchJournal journal) : ControllerBase
{
    [HttpGet]
    public IActionResult Overview()
    {
        var current = store.Read();
        if (current != null)
        {
            HttpContext.Items[typeof(Research)] = current;
            Response.Headers[JournalExtensions.Header] = current.OriginalTraceId ?? current.Id;
            Response.Headers["X-Delivery"] = receipts.Issue(current, false);
            journal.Write(Operation.HttpSnapshot, current);
        }

        return Ok(new { current, archive = store.Archive() });
    }

    [HttpPost("{id}/received")]
    public IActionResult Received(string id, [FromBody] Receipt receipt) =>
        research.Read(id) is { } run && receipts.Confirm(receipt.Ticket, run, receipt.Version, receipt.Signal)
            ? NoContent() : NotFound();

    public sealed record Receipt(string Ticket, long Version, bool Signal);

    [HttpGet("{id}")]
    public IActionResult Read(string id) => research.Read(id) is { } run ? Ok(run) : NotFound();

    [HttpPost]
    public IActionResult Start([FromBody] JsonElement body)
    {
        var errors = new Dictionary<string, string[]>();
        var result = research.Start(Request.Headers["Idempotency-Key"].ToString(), body, errors,
            Response.Headers[JournalExtensions.Header].ToString());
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
