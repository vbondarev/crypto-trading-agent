namespace Simulator.Core.Tests.Indicators;

internal sealed record SeriesOutput(IReadOnlyList<long> CloseTimes, IReadOnlyList<double?> Values, IReadOnlyList<double?> Samples);
