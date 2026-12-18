namespace Simulator.Core.Signals;

public sealed record SignalStageSnapshot(SignalScheduleMode Mode, IReadOnlyList<SignalGroupSnapshot> Groups);
