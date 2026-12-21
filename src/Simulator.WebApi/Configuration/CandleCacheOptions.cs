namespace Simulator.WebApi.Configuration;

internal sealed class CandleCacheOptions
{
    public string[] WarmupSymbols { get; set; } = [];
    public string? Percent { get; set; } = "25";
}
