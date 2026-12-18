using System.Text.Json;
using Simulator.Core.History;
using Simulator.Core.Signals;

namespace Simulator.Core.Replay;

public sealed record ReplayArtifactRun(string Name, SignalScheduleMode Schedule, ReplayReport Report, JsonElement EngineConfiguration,
    IReadOnlyDictionary<ReplaySignalStage, SignalStageCoverage> SignalCoverage, FundingCoverage FundingCoverage);
