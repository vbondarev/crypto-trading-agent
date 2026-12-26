namespace Simulator.Application.Storage.Entities;

internal sealed class CandleRow
{
    public int Minutes { get; set; } = 1;
    public long RevisionId { get; set; }
    public long InstrumentId { get; set; }
    public long OpenedAt { get; set; }
    public long ClosedAt { get; set; }
    public long AvailableAt { get; set; }
    public decimal Open { get; set; }
    public decimal High { get; set; }
    public decimal Low { get; set; }
    public decimal Close { get; set; }
    public decimal? Volume { get; set; }
    public string Source { get; set; } = null!;
}
