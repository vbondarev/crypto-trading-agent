using System.Globalization;
using System.Text;
using System.Text.Json;
using Simulator.Core.History;
using Simulator.Core.Signals;
using Simulator.Core.Veles;

namespace Simulator.Core.Replay;

public sealed record ReplayArtifactRun(string Name, SignalScheduleMode Schedule, ReplayReport Report, JsonElement EngineConfiguration,
    IReadOnlyDictionary<ReplaySignalStage, SignalStageCoverage> SignalCoverage, FundingCoverage FundingCoverage);
