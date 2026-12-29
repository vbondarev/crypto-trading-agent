namespace Simulator.Persistence.Entities;

internal sealed class StrategyAttemptEntity
{
    public Guid Id { get; set; }
    public long AccountId { get; set; }
    public Guid RunId { get; set; }
    public Guid VersionId { get; set; }
    public string Agent { get; set; } = null!;
    public string Hypothesis { get; set; } = null!;
    public string ConditionsKey { get; set; } = null!;
    public string Terms { get; set; } = null!;
    public DateTime StartedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public string? Outcome { get; set; }
    public bool Completed { get; set; }
}
