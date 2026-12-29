namespace Simulator.Persistence.Entities;

internal sealed class StrategyEmptyEntity
{
    public Guid RunId { get; set; }
    public long AccountId { get; set; }
    public DateTime FinishedAt { get; set; }
}
