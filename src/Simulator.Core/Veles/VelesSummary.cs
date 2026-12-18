using System.Text.Json;

namespace Simulator.Core.Veles;

public sealed record VelesSummary(string Url, JsonElement PlatformResults);
