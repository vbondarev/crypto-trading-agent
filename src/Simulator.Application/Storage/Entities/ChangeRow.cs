namespace Simulator.Application.Storage.Entities;

internal sealed class ChangeRow
{
    public long Version { get; set; }
    public Guid RunId { get; set; }
    public DateTime RecordedAt { get; set; }
    public string State { get; set; } = null!;
}
