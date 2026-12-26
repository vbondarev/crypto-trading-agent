namespace Simulator.Persistence.Entities;

internal sealed class PublicationRow
{
    public required string Id { get; init; }
    public required string Body { get; init; }
    public int BodyBytes { get; set; }
}
