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
        var unavailable = board.Pin(run.Id, run.Conditions.Symbol).Gap == SearchBoard.MissingRules;
        var reports = await SearchFlow.Reports(registry, HttpContext.Viewer().Owner!, run, token);
        var finished = board.Jobs.Where(j => j.Phase == SearchPhase.Done).Select(j => j.Id).ToHashSet();
        var rank = SearchRanking.Rank(run.Conditions, reports.Where(r => finished.Contains(r.Agent)));
        return Ok(new
        {
            gap = unavailable ? SearchBoard.MissingRules : Research.DisplayAction(board.Gap),
            unavailable,
            localVersion = board.LocalRules?.Version, board.ArchivedJobs, board.Evidence, board.SnapshotTime, board.CatalogKey, catalog = board.Catalog == null ? null : new
            {
                source = VelesSnapshot.Source, documents = VelesSnapshot.Documents, board.Catalog.Version,
                board.Catalog.Retrieved, board.Catalog.Fingerprint, valid = board.Catalog.ValidArchive(run.Id, run.Conditions.Symbol),
            },
            run.Id, run.Version, run.Active, run.Conditions, action = Research.DisplayAction(run.Action), run.Reason, settings.Debug, settings.Parallelism,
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

    [HttpPost("{id}/search")]
    public async Task<IActionResult> Select(string id, [FromBody] Guid[] ids, [FromQuery] bool cancel, CancellationToken token)
    {
        if (await store.Read(id, token) is not { HasSearch: true, SearchState: { } state, Cancelling: false } run || state == "{}")
        {
            return Conflict();
        }
        var board = SearchBoard.Read(state);
        if (board.Pin(run.Id, run.Conditions.Symbol).Gap == SearchBoard.MissingRules)
        {
            return Conflict(new { reason = SearchBoard.MissingRules });
        }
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
