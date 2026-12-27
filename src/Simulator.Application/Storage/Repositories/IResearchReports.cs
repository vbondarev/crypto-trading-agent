using Simulator.Application.Studies;

namespace Simulator.Application.Storage.Repositories;

using Research = Simulator.Contracts.Studies.Research;

internal interface IResearchReports : IResearchJournal
{
    Task<string?> Technical(string id, string digest, CancellationToken token);

    Task<bool> AcceptTechnical(Research expected, string json, CancellationToken token);

    Task<string?> Snapshot(string id, string owner, CancellationToken token = default);

    Task<string?> Calculation(string id, CancellationToken token = default);

    Task<string?> SaveCalculationAsync(Research expected, string json, CancellationToken token = default);

    Task<bool> AcceptMarket(Research expected, string digest, MarketAnalysis.Report report, CancellationToken token = default);
}
