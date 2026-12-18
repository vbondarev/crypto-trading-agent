using System.Text.Json;
using Simulator.Core.Signals;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Replay;

namespace Simulator.Core.Tests.Signals;

internal sealed record SignalScheduleExpectation(Dictionary<ReplaySignalStage, ExpectedSignalStage> Schedule,
    ExpectedSignalDiagnostic[] Diagnostics, GridExpectation Replay)
{
    internal static SignalScheduleExpectation Read(string path) =>
        TestFixtures.Read(Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetFileName(path))
            .Deserialize<SignalScheduleExpectation>(SignalScheduleFixture.Json)!;
}
