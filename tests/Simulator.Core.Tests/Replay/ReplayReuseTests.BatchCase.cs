using System.Security.Cryptography;
using System.Text.Json;
using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;
using Simulator.Core.Signals;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Signals;
using Xunit;

namespace Simulator.Core.Tests.Replay;

public sealed partial class ReplayReuseTests
{
    private sealed record BatchCase(string Label, SignalScheduleFixture Fixture, SignalScheduleExpectation Expected);
}
