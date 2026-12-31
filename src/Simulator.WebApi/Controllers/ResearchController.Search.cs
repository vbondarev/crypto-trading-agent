using Microsoft.AspNetCore.Mvc;
using static Simulator.Application.Studies.StrategySearch;

namespace Simulator.WebApi.Controllers;

internal sealed partial class ResearchController
{
    [HttpGet("{id}/search")]
    public async Task<IActionResult> Search(string id, [FromServices] IStrategyRegistry registry,
        [FromServices] SearchSettings settings, CancellationToken token)
    {
        if (await store.Read(id, token) is not { SearchState: { } state } run || state == "{}")
        {
            return NotFound();
        }
        var board = SearchBoard.Read(state);
        var reports = await SearchFlow.Reports(registry, HttpContext.Viewer().Owner!, run, token);
        var finished = board.Jobs.Where(j => j.Phase == SearchPhase.Done).Select(j => j.Id).ToHashSet();
        var rank = SearchRanking.Rank(run.Conditions, reports.Where(r => finished.Contains(r.Agent)));
        return Ok(new
        {
            board.Gap, board.Evidence, board.SnapshotTime, board.CatalogKey, catalog = board.Catalog == null ? null : new
            {
                source = VelesSnapshot.Source, documents = VelesSnapshot.Documents, board.Catalog.Version,
                board.Catalog.Retrieved, board.Catalog.Fingerprint, valid = board.Catalog.Valid(run.Id, run.Conditions.Symbol),
            },
            run.Id, run.Version, run.Active, run.Conditions, run.Action, run.Reason, settings.Debug, settings.Parallelism,
            jobs = board.Jobs.Select(job =>
            {
                var results = reports.Where(r => r.Agent == job.Id).ToArray();
                return new
                {
                    job.Id, job.Proposal, job.Phase, job.Offered, job.Exclusion, job.Reason, job.History, job.Comparison,
                    count = results.Length,
                    passed = results.Where(r => r.Failure(run.Conditions) == null)
                        .OrderByDescending(r => r.Net).ThenBy(r => r.Attempt)
                        .Select(r => new { card = r, drop = r.Sensitivity.Max(n => r.Drop(n)) }),
                    rejected = settings.Debug ? results.Where(r => r.Failure(run.Conditions) != null)
                        .Select(r => new { r.Name, r.Net, r.MonthlyReturn, r.Loss, reason = r.Failure(run.Conditions) }) : null,
                };
            }),
            ranking = rank.Select(r => new { r.Rank, r.Result.Attempt, r.Result.Agent }),
        });
    }

    [HttpPost("{id}/search/veles/current")]
    public async Task<IActionResult> CurrentObservation(string id, [FromBody] Guid ticket, [FromServices] VelesReader reader,
        CancellationToken token) =>
        await reader.Current(id, HttpContext.Viewer(), ticket, token) ? NoContent() : StatusCode(403);

    [HttpPost("{id}/search/veles")]
    public async Task<IActionResult> Observe(string id, [FromBody] VelesQuery query, [FromServices] VelesReader reader, [FromQuery] bool compare,
        CancellationToken token)
    {
        var viewer = HttpContext.Viewer();
        if (await store.Read(id, token) is not { HasSearch: true, SearchState: not null } run ||
            await store.Access(id, token) is not { } access || access.Owner != viewer.Owner || access.Profile != viewer.Profile)
        {
            return StatusCode(403);
        }
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, viewer.Revocation.Token);
        try
        {
            var observation = await reader.Observe(run, access, query, compare, lifetime.Token);
            if (observation == null)
            {
                return Conflict();
            }
            return viewer.Valid ? Ok(observation) : Unauthorized();
        }
        catch (Exception e) when (!token.IsCancellationRequested)
        {
            return StatusCode(e is UnauthorizedAccessException ? 403 : 422, new { reason = VelesReader.Failure(e) });
        }
    }

    [HttpPost("{id}/search")]
    public async Task<IActionResult> Select(string id, [FromBody] Guid[] ids, [FromQuery] bool cancel, CancellationToken token)
    {
        if (await store.Read(id, token) is not { HasSearch: true, SearchState: { } state, Cancelling: false } run || state == "{}")
        {
            return Conflict();
        }
        var board = SearchBoard.Read(state);
        if (cancel && board.Gap == null)
        {
            return BadRequest();
        }
        var selected = board.Gap == null ? board.Select(ids.ToHashSet()) :
            ids.Length == 0 ? board with
            {
                Gap = null,
                Jobs = board.Jobs.Select(j => j.Phase == SearchPhase.Waiting
                    ? j with { Phase = SearchPhase.Queued, Reason = null } : j).ToArray(),
            } : null;
        if (selected == null)
        {
            return BadRequest();
        }
        if (board.Gap == null && selected.Jobs.SequenceEqual(board.Jobs))
        {
            return Ok(run.Snapshot());
        }
        var next = run with
        {
            SearchState = selected.Encode(), Active = true, Finished = null, State = ResearchStatus.Analysis,
            Session = null, Reason = null, Cancelling = cancel, Action = cancel ? "Отмена" : "Проверка гипотез",
        };
        return await store.Change(run, next, token) is { } saved ? Accepted(saved.Snapshot()) : Conflict();
    }
}
