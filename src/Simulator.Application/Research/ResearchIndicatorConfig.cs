using System.Text.Json;

namespace Simulator.Application.Research;

internal sealed record ResearchIndicatorConfig(string Name, Dictionary<string, JsonElement>? Parameters = null);
