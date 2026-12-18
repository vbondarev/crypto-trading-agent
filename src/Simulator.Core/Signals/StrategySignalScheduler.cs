using System.Collections.ObjectModel;
using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;

namespace Simulator.Core.Signals;

public static class StrategySignalScheduler
{
    private const long MinuteMs = PreparedReplay.MinuteMs;

    internal static ScheduledSignalStage EvaluateClosedWindow(ClosedSeries source, SignalCondition[][] groups, long start, long end,
        bool reuseSignals)
    {
        var rules = new SignalStageRules(groups);
        ValidateRules(rules, false);
        return BuildStage(source, rules, SignalScheduleMode.UnionCloses, checked(start + 1), checked(end + 1), null, reuseSignals);
    }

    public static ScheduledReplaySignals Build(ClosedSeries source, SignalStrategy strategy, ReplayOptions options,
        long startMs, long endMs, SignalScheduleMode? entryOverride = null)
    {
        if (startMs < 0 || startMs >= endMs || startMs % MinuteMs != 0 || endMs % MinuteMs != 0)
        {
            throw new ArgumentException("Expected an ordered, minute-aligned replay window.");
        }

        if (!Enum.IsDefined(strategy.Mode) || entryOverride is { } mode && !Enum.IsDefined(mode))
        {
            throw new ArgumentException("Unknown evaluation schedule.", nameof(strategy));
        }

        var rules = new Dictionary<ReplaySignalStage, SignalStageRules> { [ReplaySignalStage.Entry] = strategy.Entry };
        if (options.Exit != "partial")
        {
            rules.Add(ReplaySignalStage.Exit, strategy.Exit ?? throw new ArgumentException("Exit requires filter groups."));
        }
        else if (strategy.Exit is { Groups.Length: > 0 } or { Clocks: not null })
        {
            throw new ArgumentException("Partial take-profits do not use exit groups.", nameof(strategy));
        }

        if (strategy.Add is { } add)
        {
            if (options.Grid?.Mode != GridCode.Signal)
            {
                throw new ArgumentException("Add groups require SIGNAL order mode.", nameof(strategy));
            }

            rules.Add(ReplaySignalStage.Add, add);
        }

        if ((options.SignalStop is null) != (strategy.Stop is null))
        {
            throw new ArgumentException("Signal stop settings and filter groups must be supplied together.", nameof(strategy));
        }

        if (strategy.Stop is { } stop)
        {
            rules.Add(ReplaySignalStage.Stop, stop);
        }

        var perGroup = strategy.Mode == SignalScheduleMode.PerGroup;
        foreach (var rule in rules.Values)
        {
            ValidateRules(rule, perGroup);
        }

        var entryMode = entryOverride ?? strategy.Mode;
        if (entryMode == SignalScheduleMode.PerGroup && !perGroup)
        {
            throw new ArgumentException("Per-group entry requires configured group schedules.", nameof(strategy));
        }

        if (entryMode == SignalScheduleMode.LegacyTriggerOnly && strategy.LegacyTriggerMinutes is not > 0)
        {
            throw new ArgumentException("Legacy trigger interval must be a positive integer.", nameof(strategy));
        }

        var actionMode = perGroup ? SignalScheduleMode.PerGroup : SignalScheduleMode.UnionCloses;
        var actionStart = startMs + 1;
        var entryStart = options is { Calculation: "Full Candle" or "Tick Data", NextOpen: true, FirstOrderOffset: 0 }
            ? startMs : actionStart;
        var scheduleEnd = options.NextOpen ? checked(endMs + 1) : endMs;
        var result = new Dictionary<ReplaySignalStage, ScheduledSignalStage>();
        foreach (var (stage, rule) in rules)
        {
            var entry = stage == ReplaySignalStage.Entry;
            var schedule = entry ? entryMode : actionMode;
            var start = entry ? entryStart : actionStart;
            result.Add(stage, BuildStage(source, rule, schedule, start, scheduleEnd, strategy.LegacyTriggerMinutes));
        }

        return new(startMs, endMs, options, entryOverride == SignalScheduleMode.LegacyTriggerOnly,
            strategy.LegacyAddUsesExitSignals, result);
    }

    private static void ValidateRules(SignalStageRules rule, bool perGroup)
    {
        if (rule.Groups.Length == 0 || rule.Groups.Any(group => group.Length == 0))
        {
            throw new ArgumentException("Empty filter group would permit unconditional entries.");
        }

        if (!perGroup)
        {
            if (rule.Clocks is not null)
            {
                throw new ArgumentException("Group schedules require per-group mode.");
            }

            return;
        }

        if (rule.Clocks is not { } clocks || clocks.Length != rule.Groups.Length)
        {
            throw new ArgumentException("Expected one schedule per group.");
        }

        foreach (var clock in clocks)
        {
            var valid = clock.Mode switch
            {
                SignalGroupClockMode.ArgumentCloses => clock.Intervals is null,
                SignalGroupClockMode.FixedCloses => clock.Intervals is { Count: > 0 } intervals
                    && intervals.All(interval => interval > 0) && intervals.Distinct().Count() == intervals.Count,
                _ => false,
            };
            if (!valid)
            {
                throw new ArgumentException("Invalid group schedule.");
            }
        }
    }

    private static ScheduledSignalStage BuildStage(ClosedSeries source, SignalStageRules rule, SignalScheduleMode mode,
        long start, long end, int? legacyMinutes, bool reuseSignals = true) =>
        reuseSignals && source.SignalCache is { } cache
            ? cache.GetOrAdd(rule, mode, start, end, legacyMinutes,
                snapshot => CalculateStage(source, snapshot, mode, start, end, legacyMinutes))
            : CalculateStage(source, rule, mode, start, end, legacyMinutes);

    private static ScheduledSignalStage CalculateStage(ClosedSeries source, SignalStageRules rule, SignalScheduleMode mode,
        long start, long end, int? legacyMinutes)
    {
        var conditions = rule.Groups.Select(group => group.Select(filter => Bind(source, filter)).ToArray()).ToArray();
        var intervals = conditions.Select(group => group.SelectMany(ArgumentIntervals).Distinct().Order().ToArray()).ToArray();
        var shared = mode == SignalScheduleMode.LegacyTriggerOnly ? [legacyMinutes!.Value]
            : intervals.SelectMany(group => group).Distinct().Order().ToArray();
        var clocks = new Dictionary<string, long[]>();
        var groups = new BoundSignalGroup[conditions.Length];
        for (var i = 0; i < groups.Length; i++)
        {
            var clock = rule.Clocks?[i];
            var groupIntervals = mode != SignalScheduleMode.PerGroup ? shared
                : clock!.Mode == SignalGroupClockMode.FixedCloses ? clock.Intervals!.Order().ToArray() : intervals[i];
            var key = string.Join(',', groupIntervals);
            if (!clocks.TryGetValue(key, out var times))
            {
                times = groupIntervals.SelectMany(interval =>
                {
                    var width = interval * MinuteMs;
                    return source.GetCandles(interval).Select(bar => bar.Prices.StartMs + width);
                }).Where(t => start <= t && t < end).Distinct().Order().ToArray();
                clocks.Add(key, times);
            }
            groups[i] = new(groupIntervals, times, conditions[i]);
        }

        return new(mode, groups);
    }

    private static IEnumerable<int> ArgumentIntervals(BoundSignalCondition condition)
    {
        if (condition.Left.Series is not null)
        {
            yield return condition.Left.Argument.Spec.IntervalMinutes;
        }

        if (condition.Right.Series is not null)
        {
            yield return condition.Right.Argument.Spec.IntervalMinutes;
        }
    }

    private static BoundSignalCondition Bind(ClosedSeries source, SignalCondition filter)
    {
        if (!Enum.IsDefined(filter.Operator))
        {
            throw new ArgumentException("Unsupported comparison.", nameof(filter));
        }

        return new(Bind(source, filter.Left), filter.Operator, Bind(source, filter.Right));
    }

    private static BoundSignalOperand Bind(ClosedSeries source, SignalOperand operand)
    {
        if (operand.Spec.Kind == ClosedValueKind.Constant)
        {
            return new(operand, null);
        }

        ArgumentOutOfRangeException.ThrowIfNegative(operand.Shift);
        return new(operand, source.GetSeries(operand.Spec));
    }
}

public sealed class ScheduledReplaySignals
{
    private readonly ReplayOptions options;
    private readonly long startMs;
    private readonly long endMs;
    private readonly bool legacyAddUsesExitSignals;

    internal ScheduledReplaySignals(long startMs, long endMs, ReplayOptions options, bool allowLegacyReentry,
        bool legacyAddUsesExitSignals, Dictionary<ReplaySignalStage, ScheduledSignalStage> stages)
    {
        this.startMs = startMs;
        this.endMs = endMs;
        this.legacyAddUsesExitSignals = legacyAddUsesExitSignals;
        var grid = options.Grid;
        if (grid is not null)
        {
            grid = grid with { Offsets = grid.Offsets.ToArray(), Weights = grid.Weights.ToArray() };
        }

        if (allowLegacyReentry)
        {
            grid = (grid ?? new([0], [1])) with { AllowEntryOnExitBar = true };
        }

        this.options = options with
        {
            Grid = grid,
            PartialExit = options.PartialExit is { } partial ? partial with { Takes = partial.Takes.ToArray() } : null,
        };
        Stages = new ReadOnlyDictionary<ReplaySignalStage, ScheduledSignalStage>(stages);
    }

    public IReadOnlyDictionary<ReplaySignalStage, ScheduledSignalStage> Stages { get; }

    public IReadOnlyDictionary<ReplaySignalStage, SignalStageSnapshot> Describe(long timeMs)
    {
        if (timeMs <= startMs || timeMs > endMs)
        {
            throw new ArgumentOutOfRangeException(nameof(timeMs), "Diagnostic minute is outside the replay period.");
        }

        return Stages.ToDictionary(pair => pair.Key, pair => pair.Value.Describe(timeMs));
    }

    public PreparedReplay PrepareReplay(IReadOnlyList<Candle> trade, IReadOnlyList<Candle> mark, InstrumentRules instrument,
        IReadOnlyDictionary<long, double>? funding = null) =>
        new(trade, mark, startMs, endMs, StageEvents(ReplaySignalStage.Entry), instrument, options, funding, Actions());

    public PreparedReplay PrepareReplay(ReplayDataset dataset) =>
        dataset.Prepare(startMs, endMs, StageEvents(ReplaySignalStage.Entry), options, Actions());

    public PreparedReplay PrepareReplay(IReadOnlyList<HistoryBar> trade, IReadOnlyList<Candle> mark,
        InstrumentRules instrument, IReadOnlyDictionary<long, double>? funding, string symbol,
        IReadOnlyList<TradeTickBatch> tickBatches) =>
        new(trade, mark, startMs, endMs, StageEvents(ReplaySignalStage.Entry), instrument, options, funding, Actions(),
            symbol, tickBatches);

    private ReplayActionStreams Actions()
    {
        var add = !Stages.ContainsKey(ReplaySignalStage.Add) && legacyAddUsesExitSignals && options.Grid?.Mode == GridCode.Signal
            ? ReplaySignalStage.Exit : ReplaySignalStage.Add;
        return new(StageEvents(add).ToArray(), StageEvents(ReplaySignalStage.Exit).ToArray(),
            StageEvents(ReplaySignalStage.Stop).ToArray());
    }

    private IReadOnlyList<long> StageEvents(ReplaySignalStage stage) =>
        Stages.TryGetValue(stage, out var data) ? data.Events : [];
}
