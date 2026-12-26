namespace Simulator.Application.Storage.Entities;

// Только подтверждённый обход всего публичного списка. Время отдельных статей не доказывает охват.
internal sealed class CoverageScanRow
{
    public required string Source { get; init; }
    public long Started { get; init; }
    public long Completed { get; init; }
    public int Pages { get; init; }
    public int Publications { get; init; }
}
