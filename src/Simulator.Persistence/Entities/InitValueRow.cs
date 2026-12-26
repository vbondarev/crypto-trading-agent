namespace Simulator.Persistence.Entities;

internal sealed class InitValueRow
{
    public string TableName { get; set; } = null!;
    public string RowKey { get; set; } = null!;
    public string Payload { get; set; } = null!;
}
