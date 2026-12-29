namespace Simulator.Persistence.Entities;

internal sealed class StrategyVersionEntity
{
    public Guid Id { get; set; }
    public long AccountId { get; set; }
    public Guid? ParentId { get; set; }
    public int Revision { get; set; }
    public string Fingerprint { get; set; } = null!;
    public string Definition { get; set; } = null!;
    public bool Built { get; set; }
}
