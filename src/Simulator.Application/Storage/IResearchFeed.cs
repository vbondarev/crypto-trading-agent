namespace Simulator.Application.Storage;

using Research = Simulator.Contracts.Studies.Research;

internal interface IResearchFeed
{
    Task<long> LatestVersion(CancellationToken token = default);

    Task<List<Research>> Changes(long after, string owner, CancellationToken token = default);
}
