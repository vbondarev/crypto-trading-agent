using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Signals;

namespace Simulator.Core.Replay;

public sealed record ReplayBatchRequest(string Id, long StartMs, long EndMs, ReplayOptions Options, SignalStrategy Strategy,
    SignalScheduleMode? EntryOverride = null);
