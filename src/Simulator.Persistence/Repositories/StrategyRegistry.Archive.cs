using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using static Simulator.Application.Studies.StrategySearch;

namespace Simulator.Persistence.Repositories;

internal sealed partial class StrategyRegistry
{
    public async Task<StrategyArchiveRow[]> ArchiveAsync(string owner, CancellationToken token)
    {
        var sources = Sources(owner);
        var empty = await (from e in db.StrategyEmpty
                           join s in sources on e.RunId equals s.Id
                           select new { s.Number, s.Form, e.FinishedAt }).ToListAsync(token);
        var results = await (from a in db.StrategyAttempts
                             join s in sources on a.RunId equals s.Id
                             join v in db.StrategyVersions on new { a.AccountId, Id = a.VersionId } equals new { v.AccountId, v.Id }
                             where a.Completed
                             orderby a.FinishedAt descending, a.Id
                             select new
                             {
                                 s.Number, s.Form, a.Id, a.VersionId, v.Revision, v.Definition, a.Hypothesis,
                                 a.Terms, Finished = a.FinishedAt!.Value, a.Outcome,
                             }).ToListAsync(token);
        var checkedRuns = results.GroupBy(r => r.Number).Select(group =>
            new StrategyArchiveRow(group.Key, group.First().Finished, group.First().Form,
                group.Select(r => new StrategyCard(r.Id, r.VersionId, r.Revision,
                    JsonSerializer.Deserialize<StrategyIdea>(r.Definition)! with { Hypothesis = r.Hypothesis },
                    JsonSerializer.Deserialize<CalculationTerms>(r.Terms)!, r.Finished,
                    JsonSerializer.Deserialize<StrategyDecision>(r.Outcome!)!)).ToArray()));
        return checkedRuns.Concat(empty.Select(e => new StrategyArchiveRow(e.Number, e.FinishedAt, e.Form, [])))
            .OrderByDescending(r => r.Finished).ThenByDescending(r => r.Number).ToArray();
    }
}
