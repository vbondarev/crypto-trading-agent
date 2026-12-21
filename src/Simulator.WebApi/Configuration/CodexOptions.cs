namespace Simulator.WebApi.Configuration;

internal sealed record CodexOptions(Uri McpAddress, TimeSpan Interrupt, TimeSpan Completion, bool Simulated, string? Home);
