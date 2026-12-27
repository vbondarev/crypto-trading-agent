namespace Simulator.Persistence.Entities;

internal sealed class TechnicalEntity
{
    public Guid RunId { get; set; }
    public string Report { get; set; } = null!;
    public string Digest { get; set; } = null!;
}
