using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Simulator.Persistence.Database;
using Simulator.Persistence.Entities;
using static Simulator.Application.Studies.StrategySearch;

namespace Simulator.Persistence.Repositories;

internal sealed partial class StrategyRegistry(ResearchDb db, ILogger<StrategyRegistry>? log = null) : IStrategyRegistry
{
    private static readonly TimeSpan Duration = TimeSpan.FromMinutes(5);

    private sealed class Source
    {
        public required Guid Id { get; init; }
        public required long Account { get; init; }
        public required long Number { get; init; }
        public required Conditions Form { get; init; }
    }

    private IQueryable<Source> Sources(string owner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        return from run in db.ResearchRuns.AsNoTracking()
               join account in db.Accounts on run.AccountId equals account.Id
               join instrument in db.Instruments on run.InstrumentId equals instrument.Id
               join p in db.ResearchParameters on run.Id equals p.RunId
               where account.CodexOwnerKey == owner && !run.IsProbe
               select new Source
               {
                   Id = run.Id, Account = run.AccountId, Number = run.RunNo,
                   Form = new Conditions(instrument.Symbol, p.Side, p.StartAt, p.EndAt, p.Deposit, p.Capital,
                       p.Leverage, p.Reinvest, p.Gain, p.Loss, p.Sensitivity),
               };
    }

    private async Task<T> WriteAsync<T>(string owner, Guid runId, string action,
        Func<Source, DateTime, Task<(T Value, string Status)>> change, CancellationToken token)
    {
        var operation = Guid.NewGuid();
        void Record(string status) => log?.LogInformation(
            "StrategyRegistry {OperationId} {ResearchId} {Action} {Status}", operation, runId, action, status);
        Record("Started");
        try
        {
            using var write = db.BeginWrite();
            await using var tx = await db.Database.BeginTransactionAsync(token);
            var source = await Sources(owner).SingleOrDefaultAsync(r => r.Id == runId, token)
                ?? throw new UnauthorizedAccessException();
            // Положительный ключ аккаунта не пересекается с ключами журнала -1 и -2.
            // Сериализуем проверку и изменение до commit, расчёт выполняется после возврата.
            await db.LockJournal(source.Account, token);
            // Время после ожидания блокировки, единое для всех процессов и независимое от часов клиента.
            var now = await db.Database.SqlQueryRaw<DateTime>("""SELECT clock_timestamp() AS "Value" """).SingleAsync(token);
            var result = await change(source, now);
            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
            Record(result.Status);
            return result.Value;
        }
        catch (OperationCanceledException)
        {
            Record("Cancelled");
            throw;
        }
        catch (Exception error)
        {
            log?.LogError("StrategyRegistry {OperationId} {ResearchId} {Action} failed {Failure}",
                operation, runId, action, error.GetType().Name);
            throw;
        }
    }

    public async Task<StrategyLease?> ReserveAsync(StrategyJob job, StrategyCandidate candidate, CancellationToken token) =>
        (await ReservePendingAsync(job, candidate, token)).Lease;

    public Task<StrategyReservation> ReservePendingAsync(StrategyJob job, StrategyCandidate candidate, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(job.Agent);
        var idea = candidate.Idea;
        var definition = JsonSerializer.Serialize(idea);
        var key = JsonSerializer.Deserialize<StrategyIdea>(definition)!.Fingerprint();
        return WriteAsync<StrategyReservation>(job.Owner, job.RunId, "Select", async (source, now) =>
        {
            // После пустого поиска владелец может выбрать следующую гипотезу.
            var empty = await db.StrategyEmpty.SingleOrDefaultAsync(e => e.RunId == source.Id, token);
            if (empty != null)
            {
                db.StrategyEmpty.Remove(empty);
            }
            var terms = candidate.Terms.Fingerprint(source.Form);
            var versions = db.StrategyVersions.Where(v => v.AccountId == source.Account);
            var version = await versions.SingleOrDefaultAsync(v => v.Fingerprint == key, token);
            if (version == null)
            {
                var revision = 1;
                if (idea.ParentId is Guid parent)
                {
                    var previous = await versions.SingleOrDefaultAsync(v => v.Id == parent, token)
                        ?? throw new UnauthorizedAccessException();
                    revision = previous.Revision + 1;
                }
                version = new StrategyVersionEntity
                {
                    Id = Guid.NewGuid(), AccountId = source.Account, ParentId = idea.ParentId, Revision = revision,
                    Fingerprint = key, Definition = definition,
                };
                db.StrategyVersions.Add(version);
            }
            else
            {
                var attempts = db.StrategyAttempts.Where(a => a.AccountId == source.Account && a.VersionId == version.Id);
                if (await attempts.AnyAsync(a => a.Completed && a.ConditionsKey == terms, token))
                {
                    return (new(null), "Duplicate");
                }
                bool? Legacy(string key, string json)
                {
                    try
                    {
                        var previous = JsonSerializer.Deserialize<CalculationTerms>(json);
                        if (previous == null || string.IsNullOrWhiteSpace(previous.EngineVersion) ||
                            string.IsNullOrWhiteSpace(previous.DataVersion) || string.IsNullOrWhiteSpace(previous.Interval) ||
                            string.IsNullOrWhiteSpace(previous.Rules))
                        {
                            return null;
                        }
                        return candidate.Terms.MatchesLegacy(source.Form, key, previous);
                    }
                    catch (JsonException)
                    {
                        return null;
                    }
                }
                if (candidate.Terms.EngineVersion == CalculationTerms.ResearchEngine)
                {
                    var history = attempts.Where(a => a.Completed).Select(a => new { a.ConditionsKey, a.Terms });
                    await foreach (var row in history.AsAsyncEnumerable().WithCancellation(token))
                    {
                        // Нечитаемая история не доказывает, что расчёт новый.
                        var match = Legacy(row.ConditionsKey, row.Terms);
                        if (match == null)
                        {
                            return (new(null), "InvalidTerms");
                        }
                        if (match.Value)
                        {
                            return (new(null), "Duplicate");
                        }
                    }
                }
                var busy = await attempts.SingleOrDefaultAsync(a => a.FinishedAt == null, token);
                if (busy != null)
                {
                    if (busy.ExpiresAt > now)
                    {
                        // После рестарта не отдаём действующую аренду второму процессу.
                        // Решение о повторном резерве всегда принимает БД под блокировкой аккаунта.
                        var own = busy.RunId == source.Id && busy.Agent == job.Agent &&
                            (busy.ConditionsKey == terms || Legacy(busy.ConditionsKey, busy.Terms) == true);
                        return (new(null, own), "Busy");
                    }
                    busy.FinishedAt = busy.ExpiresAt;
                    busy.Outcome = JsonSerializer.Serialize(new StrategyDecision("Срок резерва истёк"));
                    // Освободить уникальный активный ключ до INSERT в этой же транзакции.
                    await db.SaveChangesAsync(token);
                }
            }

            var attempt = new StrategyAttemptEntity
            {
                Id = Guid.NewGuid(), AccountId = source.Account, RunId = source.Id, VersionId = version.Id,
                Agent = job.Agent, Hypothesis = idea.Hypothesis, ConditionsKey = terms,
                Terms = JsonSerializer.Serialize(candidate.Terms), StartedAt = now, ExpiresAt = now + Duration,
            };
            db.StrategyAttempts.Add(attempt);
            return (new(new(attempt.Id, version.Id, !version.Built, attempt.ExpiresAt)), "Reserved");
        }, token);
    }

    public Task<bool> BuiltAsync(StrategyJob job, Guid attemptId, CancellationToken token) =>
        ChangeAsync(job, attemptId, "Built", null, token);

    public Task<bool> RenewAsync(StrategyJob job, Guid attemptId, CancellationToken token) =>
        ChangeAsync(job, attemptId, "Renew", null, token);

    public Task<bool> FinishAsync(StrategyJob job, Guid attemptId, StrategyDecision decision, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(decision.Reason);
        if (decision.Metrics is { Trades: < 0 } or { Drawdown: < 0 } ||
            (decision.Rejected && decision.Metrics == null) || (decision.Cancelled && decision.Metrics != null))
        {
            throw new ArgumentException("Несовместимые данные результата.", nameof(decision));
        }
        return ChangeAsync(job, attemptId, "Finish", decision, token);
    }

    private Task<bool> ChangeAsync(StrategyJob job, Guid id, string action, StrategyDecision? decision, CancellationToken token) =>
        WriteAsync<bool>(job.Owner, job.RunId, action, async (source, now) =>
        {
            var row = await db.StrategyAttempts.SingleOrDefaultAsync(a => a.AccountId == source.Account &&
                a.RunId == source.Id && a.Id == id && a.Agent == job.Agent, token);
            if (row == null)
            {
                return (false, "Denied");
            }
            if (row.FinishedAt != null)
            {
                var same = decision != null && row.FinishedAt < row.ExpiresAt &&
                    JsonSerializer.Deserialize<StrategyDecision>(row.Outcome!) == decision;
                return (same, same ? "Replayed" : "Stale");
            }
            if (row.ExpiresAt <= now)
            {
                return (false, "Expired");
            }
            if (action == "Renew")
            {
                row.ExpiresAt = now + Duration;
                return (true, "Renewed");
            }
            var version = await db.StrategyVersions.SingleAsync(v => v.AccountId == source.Account && v.Id == row.VersionId, token);
            if (decision == null)
            {
                version.Built = true;
                return (true, "Built");
            }
            if (decision.Metrics != null && !version.Built)
            {
                return (false, "BuildRequired");
            }
            row.FinishedAt = now;
            row.Completed = decision.Metrics != null;
            row.Outcome = JsonSerializer.Serialize(decision);
            return (true, row.Completed ? decision.Rejected ? "Rejected" : "Accepted" : decision.Cancelled ? "Cancelled" : "Failed");
        }, token);

    public async Task<string[]> ReportsAsync(string owner, Guid run, CancellationToken token)
    {
        var outcomes = await (from a in db.StrategyAttempts
                              join s in Sources(owner) on a.RunId equals s.Id
                              where s.Id == run && a.Completed
                              orderby a.FinishedAt, a.Id
                              select a.Outcome).ToListAsync(token);
        return outcomes.Select(o => JsonSerializer.Deserialize<StrategyDecision>(o!)?.Report).OfType<string>().ToArray();
    }

    public Task NoCandidatesAsync(string owner, Guid runId, CancellationToken token) =>
        WriteAsync<bool>(owner, runId, "NoCandidates", async (source, now) =>
        {
            if (await db.StrategyAttempts.AnyAsync(a => a.AccountId == source.Account && a.RunId == runId, token))
            {
                throw new InvalidOperationException("У исследования уже есть попытки.");
            }
            if (!await db.StrategyEmpty.AnyAsync(e => e.RunId == runId, token))
            {
                db.StrategyEmpty.Add(new() { AccountId = source.Account, RunId = runId, FinishedAt = now });
            }
            return (true, "Empty");
        }, token);
}
