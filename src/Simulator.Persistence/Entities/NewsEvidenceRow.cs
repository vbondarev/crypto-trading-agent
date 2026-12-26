namespace Simulator.Persistence.Entities;

internal sealed class NewsEvidenceRow
{
    public Guid Revision { get; set; }
    public string PublicationId { get; set; } = null!;
    public long Observed { get; set; }
    public long Available { get; set; }
    public long PhaseAt { get; set; }
}
