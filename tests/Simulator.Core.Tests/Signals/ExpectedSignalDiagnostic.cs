using System.Text.Json;
using System.Text.Json.Serialization;
using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Signals;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Indicators;
using Simulator.Core.Tests.Replay;

namespace Simulator.Core.Tests.Signals;

internal sealed record ExpectedSignalDiagnostic(long TimeMs, Dictionary<ReplaySignalStage, SignalStageSnapshot> Stages);
