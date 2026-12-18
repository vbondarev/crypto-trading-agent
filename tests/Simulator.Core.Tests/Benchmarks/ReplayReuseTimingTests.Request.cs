using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Simulator.Core.History;
using Simulator.Core.Replay;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Replay;
using Simulator.Core.Tests.Signals;
using Xunit;

namespace Simulator.Core.Tests.Benchmarks;

public sealed partial class ReplayReuseTimingTests
{
    private sealed record Request(string Phase, int Iterations);
}
