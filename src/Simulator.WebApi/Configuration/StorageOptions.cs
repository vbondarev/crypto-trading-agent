namespace Simulator.WebApi.Configuration;

internal sealed class StorageOptions
{
    public string Directory { get; set; } = "";
    public string? Bundle { get; set; }
    public string? Archive { get; set; }
    internal string? PostgresSpacePath { get; set; }
    internal bool Simulated { get; set; }
}
