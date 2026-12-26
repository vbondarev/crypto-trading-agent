namespace Simulator.Application.Storage.Entities;

internal sealed class InstrumentRow
{
    public long Id { get; set; }
    public string Exchange { get; set; } = null!;
    public string Market { get; set; } = null!;
    public string Symbol { get; set; } = null!;
}
