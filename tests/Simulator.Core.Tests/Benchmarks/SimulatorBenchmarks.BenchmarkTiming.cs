namespace Simulator.Core.Tests.Benchmarks;

internal static partial class SimulatorBenchmarks
{
    private sealed record BenchmarkTiming(string Phase, int IterationsPerBatch, int Samples, double MinMs, double MedianMs, double MaxMs);
}
