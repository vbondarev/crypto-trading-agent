namespace Simulator.Coordinator.Configuration;

internal sealed class CodexOptions
{
    public string CoordinatorModel { get; set; } = string.Empty;
    public string CoordinatorReasoningEffort { get; set; } = string.Empty;
    public string McpAddress { get; set; } = string.Empty;
    internal Uri Endpoint => new(McpAddress);
    internal TimeSpan Interrupt { get; set; }
    internal TimeSpan Completion { get; set; }
    internal bool Simulated { get; set; }
    internal string? Home { get; set; }
}
