using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Simulator.Core.Replay;
using Simulator.Core.Tests.Fixtures;
using Xunit;

namespace Simulator.Core.Tests.Benchmarks;

internal static partial class SimulatorBenchmarks
{
    private sealed record BenchmarkTiming(string Phase, int IterationsPerBatch, int Samples, double MinMs, double MedianMs, double MaxMs);
}
