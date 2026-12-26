namespace Simulator.Application.Storage.Repositories;

using Research = Simulator.Contracts.Studies.Research;

internal interface IResearchJournal
{
    Task<Research?> Read(string? id = null, CancellationToken token = default);

    Task<Research?> Change(Research expected, Research next, CancellationToken token = default);

    Task<(string Owner, Guid Profile)?> Access(string id, CancellationToken token = default);

    Task<List<Research>> ActiveRuns(CancellationToken token = default);
}
