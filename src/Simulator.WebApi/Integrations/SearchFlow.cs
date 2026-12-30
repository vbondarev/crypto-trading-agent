using System.Text.Json;
using static Simulator.Application.Studies.StrategySearch;

namespace Simulator.WebApi.Integrations;

internal sealed class SearchFlow(ScopedOperation<IResearchJournal> journal, IServiceScopeFactory scopes,
    VelesReader veles, SearchModel model, SearchSimulation simulation, SearchSettings settings, ILogger<SearchFlow> logger)
{
    private readonly ScopedOperation<IStrategyRegistry> registry = new(scopes);

    private sealed record Answer(string? Stop, string? Comparison, Trial? Candidate);

    internal static async Task<SearchResult[]> Reports(IStrategyRegistry store, string owner, Research run, CancellationToken token) =>
        (await store.ReportsAsync(owner, Guid.Parse(run.Id), token))
            .Select(s => JsonSerializer.Deserialize<SearchResult>(s)!).DistinctBy(r => r.Attempt).ToArray();

    internal async Task<Research> Step(Research run, CancellationToken token)
    {
        var access = await journal.Run(s => s.Access(run.Id, token)) ?? throw new UnauthorizedAccessException();
        var board = run.SearchState == "{}" ? null : SearchBoard.Read(run.SearchState!);
        if (run.Cancelling)
        {
            return Finish(run, board?.Cancel() ?? new([]), "Проверка отменена");
        }
        if (board?.Catalog == null || !board.Catalog.Valid(run.Id, run.Conditions.Symbol))
        {
            board ??= new([]) { AwaitingAnalyst = true };
            try
            {
                var data = await veles.Read(run, access, new("catalog"), token);
                var catalog = VelesCatalog.Parse(run.Id, run.Conditions.Symbol, data);
                if (board.Catalog != null)
                {
                    catalog = catalog with { Retrieved = board.Catalog.Retrieved, Fingerprint = board.Catalog.Fingerprint };
                    if (!catalog.Valid(run.Id, run.Conditions.Symbol))
                    {
                        throw new InvalidDataException();
                    }
                }
                return run with { SearchState = (board with { Catalog = catalog, Gap = null }).Encode(),
                    Action = "Возможности Veles зафиксированы" };
            }
            catch (Exception e) when (!token.IsCancellationRequested)
            {
                var reason = VelesReader.Failure(e);
                return Finish(run, board with { Gap = reason }, reason);
            }
        }
        if (board.AwaitingAnalyst)
        {
            try
            {
                var proposals = await model.Ask<Proposal[]>(run, access, SearchModel.Analyst, new { }, token);
                return Finish(run, SearchBoard.Create(proposals) with { Catalog = board.Catalog }, "Выбор гипотез");
            }
            catch (Exception e) when (!token.IsCancellationRequested)
            {
                Failure(run, Guid.Empty, e);
                return Finish(run, board with { Gap = "Нет ответа аналитика" }, "Не удалось получить гипотезы аналитика");
            }
        }
        var dispatched = board.Dispatch(settings.Parallelism);
        if (!board.Jobs.SequenceEqual(dispatched.Jobs))
        {
            return run with { SearchState = dispatched.Encode(), Action = "Исполнители проверяют гипотезы" };
        }

        var saved = await registry.Run(s => Reports(s, access.Owner, run, token));
        var tasks = board.Jobs.Select(j => j.Phase == SearchPhase.Running
            ? Advance(run, access, j, saved.Where(r => r.Agent == j.Id).ToArray(), token)
            : Task.FromResult(j));
        var next = board with { Jobs = await Task.WhenAll(tasks) };
        token.ThrowIfCancellationRequested();
        if (next.Jobs.Any(j => j.Active))
        {
            return run with { SearchState = next.Encode() };
        }
        if (next.Jobs.Any(j => j.Phase == SearchPhase.Done) && next.Jobs.All(j => !j.Offered && j.Exclusion == null))
        {
            await registry.Run(s => s.NoCandidatesAsync(access.Owner, Guid.Parse(run.Id), token));
        }
        return Finish(run, next, "Результаты проверки гипотез");
    }

    private static Research Finish(Research run, SearchBoard board, string action) =>
        (run with { SearchState = board.Encode(), Action = action }).Finish(ResearchStatus.MarketReady);

    private async Task<Assignment> Advance(Research run, (string Owner, Guid Profile) access, Assignment job,
        SearchResult[] results, CancellationToken token)
    {
        try
        {
            logger.LogInformation("Search {OriginalTraceId} {ResearchId} {AssignmentId} {Turn} {Stage}",
                run.OriginalTraceId, run.Id, job.Id, job.Turn, job.Pending == null ? "Proposal" : "Replay");
            if (job.Pending != null)
            {
                var candidate = JsonSerializer.Deserialize<Trial>(job.Pending, SearchSimulation.Json)!;
                var supported = await simulation.Check(run, new(access.Owner, Guid.Parse(run.Id), job.Id.ToString("N")),
                    job, candidate, registry, token);
                return job with
                {
                    Pending = null, Turn = job.Turn + 1, Offered = job.Offered || supported,
                    Exclusion = supported ? null : "Настройки или варианты чувствительности вне подтверждённого пересечения Veles и симулятора",
                };
            }

            var answer = await model.Ask<Answer>(run, access, SearchModel.Worker,
                new { job.Id, job.Proposal, job.Comparison, job.Turn, job.Exclusion, results }, token);
            if (!string.IsNullOrWhiteSpace(answer.Stop) && answer.Candidate == null)
            {
                var finalists = SearchRanking.Rank(run.Conditions, results);
                var history = await simulation.History(run, finalists, token);
                logger.LogInformation("Search finished {OriginalTraceId} {ResearchId} {AssignmentId} {Count}",
                    run.OriginalTraceId, run.Id, job.Id, results.Length);
                return job with { Phase = SearchPhase.Done, Reason = answer.Stop, History = history };
            }
            if (answer.Candidate == null || string.IsNullOrWhiteSpace(answer.Comparison) || answer.Stop != null ||
                (job.Comparison != null && job.Comparison != answer.Comparison))
            {
                throw new InvalidDataException();
            }
            return job with
            {
                Pending = JsonSerializer.Serialize(answer.Candidate, SearchSimulation.Json),
                Comparison = job.Comparison ?? answer.Comparison,
            };
        }
        catch (Exception e) when (!token.IsCancellationRequested)
        {
            Failure(run, job.Id, e);
            return job with { Phase = SearchPhase.Failed, Pending = null, Reason = e is FileNotFoundException or DirectoryNotFoundException or InvalidDataException
                ? "Недостаточно данных об истории, риске или издержках" : "Не удалось завершить проверку" };
        }
    }

    private void Failure(Research run, Guid assignment, Exception e) =>
        logger.LogError("Search failed {OriginalTraceId} {ResearchId} {AssignmentId} {Failure}",
            run.OriginalTraceId, run.Id, assignment, e.GetType().Name);
}
