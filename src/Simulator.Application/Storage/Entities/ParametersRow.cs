namespace Simulator.Application.Storage.Entities;

internal sealed class ParametersRow
{
    public Guid RunId { get; set; }
    public string Side { get; set; } = null!;
    public DateTime StartAt { get; set; }
    public DateTime EndAt { get; set; }
    public decimal Deposit { get; set; }
    public decimal Capital { get; set; }
    public decimal Gain { get; set; }
    public decimal Loss { get; set; }
    public decimal Sensitivity { get; set; }
    public int Leverage { get; set; }
    public int Reinvest { get; set; }
}
