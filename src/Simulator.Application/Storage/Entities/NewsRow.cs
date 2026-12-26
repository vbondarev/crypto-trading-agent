namespace Simulator.Application.Storage.Entities;

internal sealed class NewsRow
{
    public Guid RunId { get; init; }
    public required string Sources { get; init; }
    public required string Evidence { get; init; }
    public required string Report { get; init; }
    public required string Digest { get; init; }
}
