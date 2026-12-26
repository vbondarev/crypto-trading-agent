namespace Simulator.Persistence.Entities;

internal sealed class ResultRow
{
    public Guid RunId { get; set; }
    public string CalculationDigest { get; set; } = null!;
    public string Calculation { get; set; } = null!;
    public DateTime CalculatedAt { get; set; }
    public string? Snapshot { get; set; }
    public DateTime? AcceptedAt { get; set; }
}
