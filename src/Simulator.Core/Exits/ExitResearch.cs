using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Core.Exits;

public sealed record ExitContinuation(string ReferenceStatus, double? ReferencePeakUsdt, double? ReferencePnlAtExitUsdt,
    double? MissedContinuationObservedUsdt, double? MissedContinuationUsdt, bool? StrongContinuation);

public sealed record ResearchedTrade(ClosedTrade Execution, long SignalMs, double PeakNetUsdt,
    double PeakGivebackUsdt, ReplayTradeStatistics Statistics, ExitContinuation Continuation);

public sealed record ExitRetention(int Trades, double? GivebackMedianUsdt, double? GivebackMeanUsdt,
    double GivebackTotalUsdt, int MissedEvaluable, double? MissedMedianUsdt, double MissedTotalUsdt, int ExitsWithMissedMove);

public sealed record FixedExitStudy(string Name, double NetUsdtPerOriginalSignal, double NetUsdt, double DrawdownUsdt,
    double? MedianHours, ExitRetention Retention, ExitRetention RetentionStrong, int OutsideReference, int CutoffCensored,
    IReadOnlyList<ResearchedTrade> Trades, IReadOnlyList<ReplayEquityPoint> EquityCurve);

public sealed record PairedRetention(FixedExitRetentionPair CommonClosedSignals, FixedExitRetentionPair CommonStrongSignals);
public sealed record FixedExitRetentionPair(ExitRetention Near, ExitRetention Far);
public sealed record FixedExitComparison(FixedExitStudy Near, FixedExitStudy Far, PairedRetention PairedRetention);

public static partial class ExitResearch
{
    private sealed record Candidate(string Id, ExitResearchTake Take, ExitResearchProtection? Protection);
    private sealed record MeasuredTrade(ClosedTrade Execution, EvaluatedTrade Observations, ReplayTradeStatistics Statistics);
    private sealed record ReplayWithValues(double Net, double Fees, double Funding, int Missed, bool Open, int Cancellations,
        int AmbiguousEntries, int RejectedEntries, int RejectedTakes, int RejectedAdds, int PartialFills, int SignalStopExits,
        int BreakEvenExits, int BlockedTakeSignals, int StopsAfterBlockedTake, ReplayStatistics Statistics,
        MeasuredTrade[] Trades, IReadOnlyList<ReplayEquityPoint> Curve);
    private sealed record Evaluation(Candidate Candidate, ReplayOptions Engine, ReplayWithValues Replay,
        Dictionary<string, SignalStageCoverage> Coverage)
    {
        internal IReadOnlyList<ResearchedTrade> Trades { get; set; } = [];
    }

    public static FixedExitComparison CompareFixed(ExitResearchData data, FrozenEntrySignals signals, ReplayOptions engine,
        double near, double far, int referenceHorizonMinutes, double strongThreshold)
    {
        ValidateEngine(engine);
        ValidateSignals(data, signals);
        ValidateReference(referenceHorizonMinutes, strongThreshold);
        if (!double.IsFinite(far) || !(0 < near && near < far))
        {
            throw new ArgumentException("Expected two increasing positive take-profit fractions.");
        }

        var results = new[]
        {
            Evaluate(data, signals.Times, engine, new("near", new("near", "fixed", near), null),
                data.StartMs, data.EndMs, new()),
            Evaluate(data, signals.Times, engine, new("far", new("far", "fixed", far), null),
                data.StartMs, data.EndMs, new()),
        };
        Annotate(data, engine, results, data.EndMs, referenceHorizonMinutes, strongThreshold);
        var farBySignal = results[1].Trades.ToDictionary(item => item.SignalMs);
        var paired = results[0].Trades.Where(item => farBySignal.ContainsKey(item.SignalMs))
            .Select(item => (Near: item, Far: farBySignal[item.SignalMs])).ToArray();
        var strong = paired.Where(pair => IsStrong(pair.Near) && IsStrong(pair.Far)).ToArray();
        static bool IsStrong(ResearchedTrade trade) => trade.Continuation is { StrongContinuation: true, MissedContinuationUsdt: not null };
        static FixedExitRetentionPair SummarizePairs(IEnumerable<(ResearchedTrade Near, ResearchedTrade Far)> trades) =>
            new(Summarize(trades.Select(trade => trade.Near)), Summarize(trades.Select(trade => trade.Far)));
        FixedExitStudy Project(Evaluation evaluation) => new(evaluation.Candidate.Id, evaluation.Replay.Net / signals.Times.Count,
            evaluation.Replay.Net, evaluation.Replay.Statistics.EquityDrawdown,
            Median(evaluation.Trades.Select(trade => Hours(trade.Execution))), Summarize(evaluation.Trades),
            Summarize(evaluation.Trades.Where(trade => trade.Continuation.StrongContinuation == true)),
            evaluation.Trades.Count(trade => trade.Continuation.ReferenceStatus == "exit_outside_reference"),
            evaluation.Trades.Count(trade => trade.Continuation.ReferenceStatus == "cutoff_censored"),
            evaluation.Trades, evaluation.Replay.Curve);
        return new(Project(results[0]), Project(results[1]), new(SummarizePairs(paired), SummarizePairs(strong)));
    }

    private static Evaluation Evaluate(ExitResearchData data, IReadOnlyList<long> signals, ReplayOptions engine,
        Candidate candidate, long start, long end, Dictionary<string, ScheduledSignalStage> events)
    {
        var take = candidate.Take;
        var protection = candidate.Protection;
        var takeFilter = take.Filter is { } takeName ? events[takeName] : null;
        var stopFilter = protection?.Filter is { } stopName ? events[stopName] : null;
        var options = engine with
        {
            Grid = CopyGrid(engine.Grid),
            Exit = take.Kind,
            TakeProfit = take.Profit ?? 0,
            PartialExit = CopyTakes(take.Partial),
            SignalTakeThreshold = takeFilter is not null ? take.Profit : null,
            SignalStop = stopFilter is not null ? new(protection!.Offset) : null,
        };
        var actions = new ReplayActionStreams([], takeFilter?.Events.ToArray() ?? [], stopFilter?.Events.ToArray() ?? []);
        var observed = new ReplayTradeValues(false);
        var report = ReplayEngine.RunResearch(data.Prepare(start, end, signals, options, actions), observed);
        var result = report.Replay;
        var stats = report.Statistics;
        if (stats.RawEntrySignals != signals.Count)
        {
            throw new InvalidDataException("Replay did not account for every saved entry signal.");
        }

        var coverage = new Dictionary<string, SignalStageCoverage>();
        if (takeFilter is not null)
        {
            coverage[take.Filter!] = takeFilter.Coverage;
        }

        if (stopFilter is not null)
        {
            coverage[protection!.Filter!] = stopFilter.Coverage;
        }

        var trades = result.Trades.Select((trade, i) => new MeasuredTrade(trade, observed.Trades[i], report.Trades[i])).ToArray();
        return new(candidate, options,
            new(result.TotalNet, result.Fees, result.Funding, result.Missed, result.Position is not null, result.PullUpCancellations,
                result.AmbiguousLimitEntries, result.RejectedOrders.Select(order => order.TimeMs).Distinct().Count(),
                result.RejectedTakeLevels, result.RejectedAdds.Count, result.PartialTakeFills, result.SignalStopExits,
                result.BreakEvenExits, result.BlockedTakeSignals, result.StopsAfterBlockedTake, stats, trades, report.EquityCurve),
            coverage);
    }

    private static void Annotate(ExitResearchData data, ReplayOptions engine, IReadOnlyList<Evaluation> evaluations,
        long end, int horizonMinutes, double threshold)
    {
        var horizon = horizonMinutes * PreparedReplay.MinuteMs;
        var groups = new Dictionary<long, List<(int Run, int Index)>>();
        var evaluated = new ResearchedTrade[evaluations.Count][];
        for (var run = 0; run < evaluations.Count; run++)
        {
            var trades = evaluations[run].Replay.Trades;
            evaluated[run] = new ResearchedTrade[trades.Length];
            for (var index = 0; index < trades.Length; index++)
            {
                var signal = trades[index].Observations.SignalMs;
                if (!groups.TryGetValue(signal, out var group))
                {
                    group = [];
                    groups.Add(signal, group);
                }
                group.Add((run, index));
            }
        }
        var reference = engine with { Exit = "reference", TakeProfit = 0, PartialExit = null,
            SignalTakeThreshold = null, SignalStop = null };
        foreach (var (signal, group) in groups)
        {
            var first = group[0];
            var deadline = checked(evaluations[first.Run].Replay.Trades[first.Index].Execution.EntryMs + horizon);
            var observed = new ReplayTradeValues(true);
            var result = ReplayEngine.RunReference(data.Prepare(signal - PreparedReplay.MinuteMs, Math.Min(end, deadline),
                [signal], reference), observed);
            var complete = deadline <= end || result.Trades.Any(trade => IsStop(trade.Reason));
            foreach (var (run, index) in group)
            {
                var item = evaluations[run].Replay.Trades[index];
                var continuation = Measure(item.Execution.ExitMs, observed.Values, complete, threshold);
                var peak = item.Observations.PeakNet;
                evaluated[run][index] = new(item.Execution, signal, peak, peak - item.Execution.Net, item.Statistics, continuation);
            }
        }
        for (var run = 0; run < evaluations.Count; run++)
        {
            evaluations[run].Trades = Array.AsReadOnly(evaluated[run]);
        }
    }

    private static ExitContinuation Measure(long exit, Dictionary<long, double> values, bool complete, double threshold)
    {
        double? peak = values.Count == 0 ? null : values.Values.Max();
        var hasExit = values.TryGetValue(exit, out var atExit);
        var observed = hasExit ? Math.Max(0, values.Where(pair => pair.Key > exit).Select(pair => pair.Value).DefaultIfEmpty(atExit).Max() - atExit)
            : (double?)null;
        return new(!hasExit ? "exit_outside_reference" : complete ? "complete" : "cutoff_censored",
            peak, hasExit ? atExit : null, observed, complete ? observed : null,
            complete && peak is { } value ? value >= threshold : null);
    }

    private static ExitRetention Summarize(IEnumerable<ResearchedTrade> trades)
    {
        var giveback = new List<double>();
        var missed = new List<double>();
        foreach (var trade in trades)
        {
            giveback.Add(trade.PeakGivebackUsdt);
            if (trade.Continuation.MissedContinuationUsdt is { } amount)
            {
                missed.Add(amount);
            }
        }
        var total = Sum(giveback);
        return new(giveback.Count, Median(giveback), giveback.Count == 0 ? null : total / giveback.Count, total,
            missed.Count, Median(missed), Sum(missed), missed.Count(amount => amount > 0));
    }

    private static double Sum(IEnumerable<double> values)
    {
        var sum = new CompensatedSum();
        foreach (var value in values)
        {
            sum.Add(value);
        }

        return sum.Value;
    }

    private static double? Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        if (sorted.Length == 0)
        {
            return null;
        }

        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 0 ? (sorted[middle - 1] + sorted[middle]) / 2 : sorted[middle];
    }

    private static double Hours(ClosedTrade trade) => (trade.ExitMs - trade.EntryMs) / 3_600_000.0;

    private static bool IsStop(string reason) => reason is ExitCode.Stop or ExitCode.BreakEven or ExitCode.SignalStop;

    private static void ValidateReference(int horizonMinutes, double threshold)
    {
        if (horizonMinutes <= 0 || !double.IsFinite(threshold) || threshold <= 0)
        {
            throw new ArgumentException("Reference horizon and strong continuation threshold must be positive.");
        }
    }

    private static void ValidateEngine(ReplayOptions options)
    {
        if (options.NextOpen || options.Reinvest != 0 || options.Calculation != "Candle" || options.SignalStop is not null
            || options.Grid is { Mode: not (GridCode.Simple or GridCode.Custom) })
        {
            throw new ArgumentException("Research requires Candle, a fixed-budget static grid, signal-close prices and ordinary protection.");
        }
    }

    private static void ValidateSignals(ExitResearchData data, FrozenEntrySignals signals)
    {
        if (signals.Times.Count == 0 || signals.Times.Any(time =>
                time <= data.StartMs || time > data.EndMs || time % PreparedReplay.MinuteMs != 0)
            || signals.Times.Distinct().Count() != signals.Times.Count)
        {
            throw new ArgumentException("Expected distinct saved signals inside the research window.", nameof(signals));
        }
    }
}
