using System.Security.Cryptography;
using System.Text.Json;
using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;
using Simulator.Core.Signals;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.History;
using Simulator.Core.Tests.Signals;
using Xunit;

namespace Simulator.Core.Tests.Indicators;

internal sealed record ResearchComparison(string Description, ClosedIndicatorSpec Spec, double?[] Values, ResearchRead[] Samples);
