using Simulator.Core.Tests.Signals;

namespace Simulator.Core.Tests.Replay;

public sealed partial class ReplayReuseTests
{
    private sealed record BatchCase(string Label, SignalScheduleFixture Fixture, SignalScheduleExpectation Expected);
}
