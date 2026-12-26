namespace Simulator.Persistence.Entities;

internal sealed class CoinRow
{
    public long Id { get; set; }
    public string Symbol { get; set; } = null!;
    public string Name { get; set; } = null!;
    public string Network { get; set; } = null!;
    public long? InstrumentId { get; set; }
}
