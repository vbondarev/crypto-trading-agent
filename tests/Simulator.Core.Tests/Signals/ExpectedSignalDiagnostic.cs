using Simulator.Core.Signals;

namespace Simulator.Core.Tests.Signals;

internal sealed record ExpectedSignalDiagnostic(long TimeMs, Dictionary<ReplaySignalStage, SignalStageSnapshot> Stages);
