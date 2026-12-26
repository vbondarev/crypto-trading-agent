namespace Simulator.Application.Storage.Entities;

internal sealed class CandleLease
{
    public Guid Id { get; set; }
    public long InstrumentId { get; set; }
    public int Minutes { get; set; }
    public long StartAt { get; set; }
    public long EndAt { get; set; }
    public DateTime ExpiresAt { get; set; }
}
