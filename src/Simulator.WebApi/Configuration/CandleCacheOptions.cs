namespace Simulator.WebApi.Configuration;

internal sealed class CandleCacheOptions
{
    public string[] WarmupSymbols { get; set; } = [];
    internal bool InContainer { get; set; }
    internal int Percent { get; set; } = 25;
}
