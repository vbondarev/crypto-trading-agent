namespace Simulator.Persistence.Entities;

internal sealed class NewsRequestRow
{
    public Guid RunId { get; set; }
    public string Snapshot { get; set; } = null!;
}
