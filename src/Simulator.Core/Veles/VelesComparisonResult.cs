using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using Simulator.Core.Replay;

namespace Simulator.Core.Veles;

public sealed record VelesComparisonResult(ClosedBalanceRounding BalanceRounding, IReadOnlyDictionary<string, object?> Fields);
