using System.Text.Json;
using System.Text.Json.Serialization;
using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Tests.Fixtures;

namespace Simulator.Core.Tests.Indicators;

internal readonly record struct SeriesQuery(long TimeMs, int Shift);
