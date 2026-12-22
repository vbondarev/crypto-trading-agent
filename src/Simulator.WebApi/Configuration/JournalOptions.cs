namespace Simulator.WebApi.Configuration;

internal sealed class JournalOptions
{
    public string Directory { get; set; } = "";
    public string OutputTemplate { get; set; } = "";
    public string JsonLines { get; set; } = "";
    internal bool Json { get; set; }
    internal LogEventLevel Level { get; set; }
    internal string Service { get; set; } = "";
    internal string DirectoryKey { get; set; } = "";
}
