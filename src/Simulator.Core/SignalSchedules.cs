namespace Simulator.Core;

public enum SignalOperator
{
    LessThan,
    GreaterThan,
    CrossUp,
    CrossDown,
}

public enum SignalScheduleMode
{
    UnionCloses,
    PerGroup,
    LegacyTriggerOnly,
}

public enum SignalGroupClockMode
{
    ArgumentCloses,
    FixedCloses,
}

public enum ReplaySignalStage
{
    Entry,
    Exit,
    Add,
    Stop,
}

public sealed record SignalOperand(ClosedIndicatorSpec Spec, int Shift = 0);
public sealed record SignalCondition(SignalOperand Left, SignalOperator Operator, SignalOperand Right);
public sealed record SignalGroupClock(SignalGroupClockMode Mode, IReadOnlyList<int>? Intervals = null);
public sealed record SignalStageRules(SignalCondition[][] Groups, SignalGroupClock[]? Clocks = null);

public sealed record SignalStrategy(SignalScheduleMode Mode, SignalStageRules Entry)
{
    public SignalStageRules? Exit { get; init; }
    public SignalStageRules? Add { get; init; }
    public SignalStageRules? Stop { get; init; }
    public int? LegacyTriggerMinutes { get; init; }
    public bool LegacyAddUsesExitSignals { get; init; }
}

public sealed record SignalGroupCoverage(int Checked, int Undefined);
public sealed record SignalStageCoverage(string Status, IReadOnlyList<SignalGroupCoverage> Groups);
public sealed record SignalOperandSnapshot(SignalOperand Argument, double? Value, long? CandleCloseMs);
public sealed record SignalConditionSnapshot(SignalOperandSnapshot Left, SignalOperator Operator, SignalOperandSnapshot Right,
    bool? Matched, SignalOperandSnapshot? PreviousLeft = null, SignalOperandSnapshot? PreviousRight = null);
public sealed record SignalGroupSnapshot(int Group, IReadOnlyList<int> Intervals, long? CheckedAtMs, bool CheckedAtEvent,
    bool? Matched, IReadOnlyList<SignalConditionSnapshot> Filters);
public sealed record SignalStageSnapshot(SignalScheduleMode Mode, IReadOnlyList<SignalGroupSnapshot> Groups);
