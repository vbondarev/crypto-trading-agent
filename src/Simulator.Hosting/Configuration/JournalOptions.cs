namespace Simulator.Hosting.Configuration;

internal sealed class JournalOptions
{
    public string Directory { get; set; } = string.Empty;
    public string OutputTemplate { get; set; } = string.Empty;
    public string JsonLines { get; set; } = string.Empty;
    internal bool Json { get; set; }
    internal LogEventLevel Level { get; set; }
    internal string Service { get; set; } = string.Empty;
    internal string DirectoryKey { get; set; } = string.Empty;
}
