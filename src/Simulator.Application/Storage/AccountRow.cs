namespace Simulator.Application.Storage;

internal sealed class AccountRow
{
    public long Id { get; set; }
    public string CodexOwnerKey { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
}
