namespace Simulator.Coordinator.Configuration;

internal sealed class CodexOptions
{
    public string McpAddress { get; set; } = string.Empty;
    internal Uri Endpoint => new(McpAddress);
    internal TimeSpan Interrupt { get; set; }
    internal TimeSpan Completion { get; set; }
    internal bool Simulated { get; set; }
    internal string? Home { get; set; }
}
