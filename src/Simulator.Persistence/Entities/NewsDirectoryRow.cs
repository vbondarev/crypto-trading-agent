namespace Simulator.Persistence.Entities;

internal sealed class NewsDirectoryRow
{
    public bool Singleton { get; set; }
    public Guid StorageId { get; set; }
    public long Generation { get; set; }
}
