namespace Simulator.Persistence.Entities;

internal sealed class NewsEpochRow
{
    public Guid Revision { get; set; }
    public long Generation { get; set; }
}
