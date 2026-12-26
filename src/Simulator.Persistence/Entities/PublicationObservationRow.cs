namespace Simulator.Persistence.Entities;

internal sealed class PublicationObservationRow
{
    public required string PublicationId { get; init; }
    public long Observed { get; init; }
}
