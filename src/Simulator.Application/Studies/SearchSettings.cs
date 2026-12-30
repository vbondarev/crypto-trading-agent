namespace Simulator.Application.Studies;

internal sealed class SearchSettings
{
    public int Parallelism { get; set; }
    public string EvidenceDirectory { get; set; } = string.Empty;
    public bool Debug { get; set; }
}
