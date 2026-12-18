using Simulator.Core.Indicators;

namespace Simulator.Core.Tests.Indicators;

internal sealed record ResearchComparison(string Description, ClosedIndicatorSpec Spec, double?[] Values, ResearchRead[] Samples);
