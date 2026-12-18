using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Veles;
using Simulator.Core.Veles;
using Xunit;

namespace Simulator.Core.Tests.Benchmarks;

public sealed partial class VelesTimingTests
{
    private sealed record Request(string Phase, int Iterations);
}
