using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Simulator.Core.Indicators;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Indicators;
using Xunit;

namespace Simulator.Core.Tests.Benchmarks;

public sealed partial class ResearchTimingTests
{
    private sealed record Request(string Phase, int Iterations);
}
