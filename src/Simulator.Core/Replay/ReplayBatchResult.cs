using Simulator.Core.Signals;

namespace Simulator.Core.Replay;

public sealed record ReplayBatchResult(string Id, ScheduledReplaySignals Schedule, SeriesResult Replay);
