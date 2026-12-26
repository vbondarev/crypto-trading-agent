namespace Simulator.Application.Storage.Entities;

internal sealed class RangeRow
{
    public Guid RunId { get; set; }
    public long InstrumentId { get; set; }
    public long StartAt { get; set; }
    public long EndAt { get; set; }
    public long RevisionLimit { get; set; }
    public string Digest { get; set; } = null!;
}
