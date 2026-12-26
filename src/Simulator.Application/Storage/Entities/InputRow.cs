namespace Simulator.Application.Storage.Entities;

internal sealed class InputRow
{
    public Guid RunId { get; set; }
    public long InstrumentId { get; set; }
    public long EdgeAt { get; set; }
    public string InputBody { get; set; } = null!;
}
