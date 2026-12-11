using System.Text.Json;

namespace Simulator.WebApi;

internal sealed record ResearchIndicatorConfig(string Name, Dictionary<string, JsonElement>? Parameters = null);
