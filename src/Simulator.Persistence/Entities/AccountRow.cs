namespace Simulator.Persistence.Entities;

internal sealed class AccountRow
{
    public long Id { get; set; }
    public string CodexOwnerKey { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
}
