using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Simulator.Application.Studies;

internal static class StrategySearch
{
    // Условия шага выполняются совместно. Порядок шагов значим.
    internal sealed record StrategyStep(string Action, string[] All, Dictionary<string, decimal> Parameters);

    internal sealed record StrategyIdea(string Name, string Hypothesis, StrategyStep[] Steps,
        Guid? ParentId = null, string? Change = null)
    {
        internal string Fingerprint()
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(Name);
            ArgumentException.ThrowIfNullOrWhiteSpace(Hypothesis);
            if (Steps.Length == 0 || ParentId.HasValue != !string.IsNullOrWhiteSpace(Change))
            {
                throw new ArgumentException("Нужны правила стратегии и обоснование для производной версии.");
            }
            foreach (var step in Steps)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(step.Action);
                if (step.All.Any(string.IsNullOrWhiteSpace) || step.Parameters.Keys.Any(string.IsNullOrWhiteSpace))
                {
                    throw new ArgumentException("Пустое условие или параметр.");
                }
            }
            return StrategySearch.Digest(Steps.Select(step => new
            {
                step.Action,
                All = step.All.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal),
                Values = step.Parameters.OrderBy(p => p.Key, StringComparer.Ordinal)
                    .Select(p => new { p.Key, Value = StrategySearch.Number(p.Value) }),
            }));
        }
    }

    internal sealed record CalculationTerms(string Interval, string DataVersion, string Rules, string EngineVersion,
        decimal FeePercent, decimal SlippagePercent)
    {
        internal const string ResearchEngine = "research-1";

        // #261 добавлял к версии движка SHA-256 применённых правил допуска.
        // Пересчитываем прежний ключ с ТЕКУЩЕЙ формой, чтобы различать периоды, риск и капитал.
        internal bool MatchesLegacy(Conditions form, string key, CalculationTerms previous)
        {
            const string prefix = ResearchEngine + ":";
            var version = previous.EngineVersion;
            return EngineVersion == ResearchEngine && version is not null &&
                version.Length == prefix.Length + 64 && version.StartsWith(prefix, StringComparison.Ordinal) &&
                !version.AsSpan(prefix.Length).ContainsAnyExcept("0123456789ABCDEF") &&
                this == (previous with { EngineVersion = ResearchEngine }) && previous.Fingerprint(form) == key;
        }

        internal string Fingerprint(Conditions form)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(Interval);
            ArgumentException.ThrowIfNullOrWhiteSpace(DataVersion);
            ArgumentException.ThrowIfNullOrWhiteSpace(Rules);
            ArgumentException.ThrowIfNullOrWhiteSpace(EngineVersion);
            return StrategySearch.Digest(new
            {
                form.Market, form.Symbol, form.Side, Start = form.Start.UtcTicks, End = form.End.UtcTicks,
                form.Margin, form.Profile, form.Leverage, form.Reinvest,
                Deposit = StrategySearch.Number(form.Deposit), Capital = StrategySearch.Number(form.Capital),
                Gain = StrategySearch.Number(form.Gain), Loss = StrategySearch.Number(form.Loss),
                Sensitivity = StrategySearch.Number(form.Sensitivity),
                Interval, DataVersion, Rules, EngineVersion,
                Fee = StrategySearch.Number(FeePercent), Slippage = StrategySearch.Number(SlippagePercent),
            });
        }
    }

    internal sealed record StrategyCandidate(StrategyIdea Idea, CalculationTerms Terms);
    internal sealed record StrategyLease(Guid AttemptId, Guid VersionId, bool NeedsBuild, DateTime ExpiresAt);
    internal sealed record StrategyReservation(StrategyLease? Lease, bool OwnPending = false);
    internal sealed record StrategySelection(StrategyCandidate Candidate, StrategyLease Lease);
    internal sealed record StrategyMetrics(decimal MonthlyReturn, decimal Drawdown, int Trades);
    internal sealed record StrategyDecision(string Reason, StrategyMetrics? Metrics = null, bool Rejected = false, bool Cancelled = false)
    {
        public string? Report { get; init; }
    }
    internal sealed record StrategyJob(string Owner, Guid RunId, string Agent);

    internal interface IStrategyRegistry
    {
        Task<StrategyLease?> ReserveAsync(StrategyJob job, StrategyCandidate candidate, CancellationToken token);
        Task<StrategyReservation> ReservePendingAsync(StrategyJob job, StrategyCandidate candidate, CancellationToken token);
        Task<bool> RenewAsync(StrategyJob job, Guid attemptId, CancellationToken token);
        Task<bool> BuiltAsync(StrategyJob job, Guid attemptId, CancellationToken token);
        Task<bool> FinishAsync(StrategyJob job, Guid attemptId, StrategyDecision decision, CancellationToken token);
        Task<string[]> ReportsAsync(string owner, Guid run, CancellationToken token);
        Task NoCandidatesAsync(string owner, Guid runId, CancellationToken token);
        Task<StrategyArchiveRow[]> ArchiveAsync(string owner, CancellationToken token);
    }

    internal sealed record StrategyCard(Guid Id, Guid VersionId, int Revision, StrategyIdea Idea,
        CalculationTerms Terms, DateTime Finished, StrategyDecision Decision);

    internal sealed record StrategyArchiveRow(long Number, DateTime Finished, Conditions Form, StrategyCard[] Cards)
    {
        public int Checked => Cards.Length;
        public int Rejected => Cards.Count(c => c.Decision.Rejected);
    }

    internal static string Number(decimal value) => value.ToString("G29", CultureInfo.InvariantCulture);
    internal static string Digest<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    // Исчерпание очередной партии не доказывает отсутствие кандидатов во всём поиске.
    internal static async Task<StrategySelection?> NextAsync(Func<StrategyJob, StrategyCandidate, CancellationToken, Task<StrategyLease?>> reserve, StrategyJob job,
        IEnumerable<StrategyCandidate> candidates, CancellationToken token)
    {
        foreach (var candidate in candidates)
        {
            token.ThrowIfCancellationRequested();
            var lease = await reserve(job, candidate, token);
            if (lease != null)
            {
                return new(candidate, lease);
            }
        }
        return null;
    }
}
