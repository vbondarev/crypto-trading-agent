using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Core.Exits;

public sealed record ExitResearchTake(string Id, string Kind, double? Profit = null, PartialExitOptions? Partial = null,
    string? Filter = null);

public sealed record ExitResearchProtection(string Id, string? Filter = null, double? Offset = null);

public sealed record ExitResearchPair(string Id, FrozenEntrySignals Entries, ReplayOptions Engine);

public sealed record ExitResearchRules(int ReferenceHorizonMinutes, double StrongReferencePeakUsdt, double LossLimitUsdt,
    double DrawdownLimitUsdt, double MeanGivebackLimitUsdt, double StrongMedianMissedLimitUsdt, int MinimumStrongObservations);

public sealed record ExitResearchPlan(long ValidationStartMs, IReadOnlyList<ExitResearchPair> Pairs,
    IReadOnlyList<ExitResearchTake> TakeProfits, IReadOnlyList<ExitResearchProtection> Protections,
    IReadOnlyDictionary<string, SignalCondition[][]> Filters, ExitResearchRules Rules);

public sealed record ExitCandidateSummary(string Case, string Take, string Protection, ReplayOptions Engine, int RawSignals,
    double NetUsdt, double NetPerSignalUsdt, double DrawdownUsdt, double MaxNotionalUsdt, double WorstTradeUsdt,
    double AdverseMarkUsdt, int Closed, int Open, int Missed, int PullUpCancellations, int AmbiguousEntries,
    int RejectedEntrySignals, int RejectedTakeLevels, int PartialFills, int Stops, int EarlyStops, int BreakEvenExits,
    double FeesUsdt, double FundingUsdt, double? MedianHours, int BlockedTakeProfitSignals, int StopExitsAfterBlockedTakeProfit,
    ExitRetention Retention, ExitRetention StrongRetention, bool RiskPass, IReadOnlyList<string> RiskBreaches,
    IReadOnlyDictionary<string, SignalStageCoverage> SignalCoverage, bool SignalCoveragePass, bool RetentionPass);

public sealed record ExitResearchValidation(string Status, IReadOnlyList<string> Reasons)
{
    public string Reason => Reasons[0];
    public bool Passed => Status == ValidationCode.Passed;
}

public sealed record ExitPairReport(string Id, string EntryId, string? SelectedOnTraining, ExitResearchValidation Validation,
    IReadOnlyDictionary<string, IReadOnlyList<ExitCandidateSummary>> Windows);
public sealed record ExitMatrixRow(string Pair, string Window, string Case, string Take, string Protection,
    int RawSignals, ExitCandidateSummary? Summary, ExitResearchValidation? Validation)
{
    public ExitResearchTake? TakeWithoutValidation { get; init; }
    public ExitResearchProtection? ProtectionWithoutValidation { get; init; }
}
public sealed record ExitMatrixTrade(string Pair, string Window, string Case, ResearchedTrade Trade);
public sealed record ExitMatrixResult(long StartMs, long EndMs, long ValidationStartMs, int FundingRecords, int CombinationsPerPair,
    IReadOnlyList<ExitPairReport> Pairs, IReadOnlyList<ExitMatrixRow> Matrix, IReadOnlyList<ExitMatrixTrade> Trades);

public sealed class ExitFilterPreparation
{
    internal ExitFilterPreparation(ExitResearchData data, ExitResearchPlan plan, FilterWindow[] windows)
    {
        Data = data;
        Plan = plan;
        Windows = windows;
    }

    internal ExitResearchData Data { get; }
    internal ExitResearchPlan Plan { get; }
    internal FilterWindow[] Windows { get; }
}

internal sealed record FilterWindow(string Label, long Start, long End, Dictionary<string, ScheduledSignalStage> Filters);

public static partial class ExitResearch
{
    public static ExitFilterPreparation PrepareFilters(ExitResearchData data, ExitResearchPlan plan) => PrepareFilters(data, plan, true);

    internal static ExitFilterPreparation PrepareFilters(ExitResearchData data, ExitResearchPlan plan, bool reuseSignals)
    {
        plan = plan with
        {
            Pairs = plan.Pairs.Select(pair => pair with
            {
                Entries = pair.Entries with { Times = pair.Entries.Times.ToArray() },
                Engine = pair.Engine with
                {
                    Grid = CopyGrid(pair.Engine.Grid),
                    PartialExit = CopyTakes(pair.Engine.PartialExit),
                },
            }).ToArray(),
            TakeProfits = plan.TakeProfits.Select(take => take with { Partial = CopyTakes(take.Partial) }).ToArray(),
            Protections = plan.Protections.ToArray(),
            Filters = plan.Filters.ToDictionary(filter => filter.Key, filter => filter.Value.Select(group => group.ToArray()).ToArray(),
                StringComparer.Ordinal),
        };
        var split = plan.ValidationStartMs;
        if (split <= data.StartMs || split >= data.EndMs || split % PreparedReplay.MinuteMs != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(plan), "Validation start must be inside the pilot period.");
        }

        FilterWindow Window(string label, long start, long end) => new(label, start, end, plan.Filters.ToDictionary(
            filter => filter.Key, filter => StrategySignalScheduler.EvaluateClosedWindow(data.Source, filter.Value, start, end, reuseSignals),
            StringComparer.Ordinal));

        return new(data, plan,
            [Window("train", data.StartMs, split), Window("validation", split, data.EndMs), Window("year", data.StartMs, data.EndMs)]);
    }

    private static PartialExitOptions? CopyTakes(PartialExitOptions? options) =>
        options is null ? null : options with { Takes = options.Takes.ToArray() };

    private static GridOptions? CopyGrid(GridOptions? grid) =>
        grid is null ? null : grid with { Offsets = grid.Offsets.ToArray(), Weights = grid.Weights.ToArray() };

    public static ExitMatrixResult RunMatrix(ExitResearchData data, ExitResearchPlan plan) => RunMatrix(PrepareFilters(data, plan));

    public static ExitMatrixResult RunMatrix(ExitFilterPreparation prepared)
    {
        var plan = prepared.Plan;
        var data = prepared.Data;
        var rules = plan.Rules;
        ValidateReference(rules.ReferenceHorizonMinutes, rules.StrongReferencePeakUsdt);
        if (plan.Pairs.Count == 0 || plan.Pairs.Select(pair => pair.Id).Distinct().Count() != plan.Pairs.Count)
        {
            throw new ArgumentException("Expected distinct frozen entry/grid pairs.", nameof(prepared));
        }

        var cases = Cases(plan);
        var pairs = new List<ExitPairReport>(plan.Pairs.Count);
        var matrix = new List<ExitMatrixRow>();
        var trades = new List<ExitMatrixTrade>();
        foreach (var pair in plan.Pairs)
        {
            ValidateEngine(pair.Engine);
            ValidateSignals(data, pair.Entries);
            var windows = new Dictionary<string, IReadOnlyList<ExitCandidateSummary>>();
            Candidate? selected = null;
            var validation = new ExitResearchValidation("NOT_CHECKED", ["no_training_selection"]);
            foreach (var window in prepared.Windows)
            {
                var signals = pair.Entries.Times.Where(stamp => window.Start < stamp && stamp <= window.End).ToArray();
                var candidates = window.Label == "train" ? cases : selected is null ? [] : [selected];
                var runs = signals.Length == 0 ? [] : candidates
                    .Select(candidate => Evaluate(data, signals, pair.Engine, candidate, window.Start, window.End, window.Filters)).ToArray();
                Annotate(data, pair.Engine, runs, window.End, rules.ReferenceHorizonMinutes, rules.StrongReferencePeakUsdt);
                var summaries = runs.Select(run => SummarizeCase(run, signals.Length, rules)).ToArray();
                windows.Add(window.Label, summaries);
                if (window.Label == "train")
                {
                    var chosen = Choose(summaries);
                    selected = chosen is null ? null : cases.Single(candidate => candidate.Id == chosen.Case);
                }
                else if (window.Label == "validation" && selected is not null)
                {
                    if (summaries.Length == 0)
                    {
                        validation = new(ValidationCode.Unverified, ["no_entry_signals"]);
                        matrix.Add(new(pair.Id, window.Label, selected.Id, selected.Take.Id, selected.Protection!.Id, 0, null,
                            validation)
                        {
                            TakeWithoutValidation = selected.Take with { Partial = CopyTakes(selected.Take.Partial) },
                            ProtectionWithoutValidation = selected.Protection,
                        });
                    }
                    else
                    {
                        validation = Validate(summaries[0], rules.MinimumStrongObservations);
                    }
                }

                foreach (var summary in summaries)
                {
                    matrix.Add(new(pair.Id, window.Label, summary.Case, summary.Take, summary.Protection, summary.RawSignals,
                        summary, window.Label == "validation" ? validation : null));
                }

                foreach (var run in runs)
                {
                    trades.AddRange(run.Trades.Select(trade => new ExitMatrixTrade(pair.Id, window.Label, run.Candidate.Id, trade)));
                }
            }
            pairs.Add(new(pair.Id, pair.Entries.EntryId, selected?.Id, validation, windows));
        }

        return new(data.StartMs, data.EndMs, plan.ValidationStartMs, data.FundingRecords, cases.Length, pairs.AsReadOnly(),
            matrix.AsReadOnly(), trades.AsReadOnly());
    }

    private static Candidate[] Cases(ExitResearchPlan plan)
    {
        foreach (var take in plan.TakeProfits)
        {
            var valid = take.Kind switch
            {
                "fixed" => take.Profit is > 0 && take.Partial is null && take.Filter is null,
                "partial" => take.Partial is not null && take.Filter is null,
                "signal" => take.Partial is null && take.Filter is not null && plan.Filters.ContainsKey(take.Filter),
                _ => false,
            };
            if (!valid)
            {
                throw new ArgumentException($"Invalid take-profit variant {take.Id}.");
            }
        }
        foreach (var protection in plan.Protections)
        {
            if (protection.Filter is null ? protection.Offset is not null : !plan.Filters.ContainsKey(protection.Filter))
            {
                throw new ArgumentException($"Invalid protection variant {protection.Id}.");
            }
        }

        var cases = (from take in plan.TakeProfits
                     from protection in plan.Protections
                     select new Candidate($"{take.Id}/{protection.Id}", take, protection)).ToArray();
        if (cases.Length == 0 || cases.Select(@case => @case.Id).Distinct().Count() != cases.Length)
        {
            throw new ArgumentException("Expected distinct exit combinations.");
        }

        return cases;
    }

    private static ExitCandidateSummary SummarizeCase(Evaluation run, int signals, ExitResearchRules rules)
    {
        var replay = run.Replay;
        var statistics = replay.Statistics;
        var retention = Summarize(run.Trades);
        var strong = Summarize(run.Trades.Where(trade => trade.Continuation.StrongContinuation == true));
        var worst = run.Trades.Select(trade => trade.Execution.Net).DefaultIfEmpty(0).Min();
        var breaches = new List<string>();
        if (-worst > rules.LossLimitUsdt)
        {
            breaches.Add("closed_loss_limit_exceeded");
        }

        if (statistics.NetMarkMpu > rules.LossLimitUsdt)
        {
            breaches.Add("adverse_mark_limit_exceeded");
        }

        if (statistics.EquityDrawdown > rules.DrawdownLimitUsdt)
        {
            breaches.Add("drawdown_limit_exceeded");
        }

        if (replay.RejectedEntries > 0 || replay.RejectedTakes > 0 || replay.RejectedAdds > 0)
        {
            breaches.Add("order_rejected");
        }

        var riskPass = run.Trades.Count > 0 && breaches.Count == 0;
        var retentionPass = retention.GivebackMeanUsdt <= rules.MeanGivebackLimitUsdt
            && strong.MissedEvaluable >= rules.MinimumStrongObservations && strong.MissedMedianUsdt <= rules.StrongMedianMissedLimitUsdt;
        return new(run.Candidate.Id, run.Candidate.Take.Id, run.Candidate.Protection!.Id, run.Engine, signals,
            replay.Net, replay.Net / signals, statistics.EquityDrawdown, statistics.MaxNotional, worst, statistics.NetMarkMpu,
            run.Trades.Count, replay.Open ? 1 : 0, replay.Missed, replay.Cancellations, replay.AmbiguousEntries, replay.RejectedEntries,
            replay.RejectedTakes, replay.PartialFills, statistics.StopExits, replay.SignalStopExits, replay.BreakEvenExits, replay.Fees,
            replay.Funding, Median(run.Trades.Select(trade => Hours(trade.Execution))), replay.BlockedTakeSignals, replay.StopsAfterBlockedTake,
            retention, strong, riskPass, breaches.AsReadOnly(), run.Coverage, run.Coverage.Values.All(value => value.Status == "COMPLETE"),
            retentionPass);
    }

    private static ExitCandidateSummary? Choose(IEnumerable<ExitCandidateSummary> rows) =>
        rows.Where(row => row.NetUsdt > 0 && row.RiskPass && row.RetentionPass && row.SignalCoveragePass)
            .OrderByDescending(row => row.NetPerSignalUsdt).ThenBy(row => row.DrawdownUsdt).FirstOrDefault();

    private static ExitResearchValidation Validate(ExitCandidateSummary candidate, int minimum)
    {
        var gaps = new List<string>();
        if (!candidate.SignalCoveragePass)
        {
            gaps.Add("incomplete_exit_filter_coverage");
        }

        if (candidate.StrongRetention.MissedEvaluable < minimum)
        {
            gaps.Add("insufficient_strong_continuations");
        }

        if (candidate.RiskBreaches.Count != 0)
        {
            return new(ValidationCode.Rejected, ["risk_limits_failed", .. candidate.RiskBreaches, .. gaps]);
        }

        if (gaps.Count != 0)
        {
            return new(ValidationCode.Unverified, gaps.AsReadOnly());
        }

        if (!candidate.RiskPass)
        {
            return new(ValidationCode.Rejected, ["risk_limits_failed"]);
        }

        if (candidate.NetUsdt <= 0)
        {
            return new(ValidationCode.Rejected, ["nonpositive_net"]);
        }

        if (!candidate.RetentionPass)
        {
            return new(ValidationCode.Rejected, ["profit_retention_failed"]);
        }

        return new(ValidationCode.Passed, ["profit_risk_and_retention_passed"]);
    }
}
