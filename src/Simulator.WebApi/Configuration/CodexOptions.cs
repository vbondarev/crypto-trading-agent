namespace Simulator.WebApi.Configuration;

internal sealed class CodexOptions
{
    public string McpAddress { get; set; } = "";
    public string InterruptSeconds { get; set; } = "";
    public string CompletionSeconds { get; set; } = "";
    internal Uri Endpoint { get; set; } = null!;
    internal TimeSpan Interrupt { get; set; }
    internal TimeSpan Completion { get; set; }
    internal bool Simulated { get; set; }
    internal string? Home { get; set; }
}
