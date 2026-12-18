using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Simulator.Core.Replay;
using Simulator.Core.Tests.Fixtures;
using Xunit;

namespace Simulator.Core.Tests.Benchmarks;

public sealed partial class S01TimingTests
{
    private sealed record Request(string Phase, int Iterations);
}
