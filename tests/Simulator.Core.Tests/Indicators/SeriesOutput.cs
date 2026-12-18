using System.Text.Json;
using System.Text.Json.Serialization;
using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Tests.Fixtures;

namespace Simulator.Core.Tests.Indicators;

internal sealed record SeriesOutput(IReadOnlyList<long> CloseTimes, IReadOnlyList<double?> Values, IReadOnlyList<double?> Samples);
