using Simulator.Core.Indicators;

namespace Simulator.Core.Signals;

public sealed record SignalStrategy(SignalScheduleMode Mode, SignalStageRules Entry)
{
    public SignalStageRules? Exit { get; init; }
    public SignalStageRules? Add { get; init; }
    public SignalStageRules? Stop { get; init; }
    public int? LegacyTriggerMinutes { get; init; }
    public bool LegacyAddUsesExitSignals { get; init; }
}
