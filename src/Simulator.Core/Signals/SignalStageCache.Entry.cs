namespace Simulator.Core.Signals;

internal sealed partial class SignalStageCache
{
    private sealed record Entry(Request Key, ScheduledSignalStage Stage);
}
