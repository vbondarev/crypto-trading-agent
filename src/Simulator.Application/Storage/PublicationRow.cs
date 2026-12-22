namespace Simulator.Application.Storage;

internal sealed class PublicationRow
{
    public required string Id { get; init; }
    public required string Body { get; init; }
    public long Observed { get; init; }
    public long Available { get; init; }
}
