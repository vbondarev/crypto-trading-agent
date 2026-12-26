namespace Simulator.Persistence.Entities;

internal sealed class NewsFactRow
{
    public Guid Revision { get; set; }
    public string Id { get; set; } = null!;
    public string PublicationId { get; set; } = null!;
    public long PhaseAt { get; set; }
    public long Available { get; set; }
    public string Author { get; set; } = null!;
    public string Action { get; set; } = null!;
    public string Scope { get; set; } = null!;
    public string Phase { get; set; } = null!;
    public string? Supersedes { get; set; }
    public bool Withdrawn { get; set; }
    public int FactBytes { get; set; }
}
