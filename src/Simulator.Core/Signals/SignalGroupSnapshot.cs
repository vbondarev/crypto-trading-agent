using Simulator.Core.Indicators;

namespace Simulator.Core.Signals;

public sealed record SignalGroupSnapshot(int Group, IReadOnlyList<int> Intervals, long? CheckedAtMs, bool CheckedAtEvent,
    bool? Matched, IReadOnlyList<SignalConditionSnapshot> Filters);
