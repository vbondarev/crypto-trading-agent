using System.Text.Json;
using Simulator.Application.Storage.Repositories;
using Simulator.Application.Studies;
using Simulator.Contracts.Studies;
using Simulator.DatabaseHosting.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace Simulator.Postgres.Tests;

internal sealed class TestResearch(IServiceScopeFactory scopes) : IResearchStore, IResearchJournal, IResearchFeed, IResearchReports
{
    private readonly ScopedOperation<ResearchStore> operations = new(scopes);

    public Task<Research?> FindRequest(string key, CancellationToken token = default) =>
        operations.Run(service => service.FindRequest(key, token));

    public Task<List<Research>> Archive(string owner, CancellationToken token = default) =>
        operations.Run(service => service.Archive(owner, token));

    public Task<(int Status, Research? Run)> Create(string key, JsonElement body, Conditions? conditions, Func<CancellationToken, Task<string>> archive,
        string? trace = null, string? owner = null, Guid profile = default, CancellationToken token = default) =>
        operations.Run(service => service.Create(key, body, conditions, archive, trace, owner, profile, token));

    public Task<Research?> Latest(string owner, CancellationToken token = default) =>
        operations.Run(service => service.Latest(owner, token));

    public Task<Research?> Read(string? id = null, CancellationToken token = default) =>
        operations.Run(service => service.Read(id, token));

    public Task<Research?> Change(Research expected, Research next, CancellationToken token = default) =>
        operations.Run(service => service.Change(expected, next, token));

    public Task<(string Owner, Guid Profile)?> Access(string id, CancellationToken token = default) =>
        operations.Run(service => service.Access(id, token));

    public Task<List<Research>> ActiveRuns(CancellationToken token = default) =>
        operations.Run(service => service.ActiveRuns(token));

    public Task<long> LatestVersion(CancellationToken token = default) =>
        operations.Run(service => service.LatestVersion(token));

    public Task<List<Research>> Changes(long after, string owner, CancellationToken token = default) =>
        operations.Run(service => service.Changes(after, owner, token));

    public Task<string?> Technical(string id, string digest, CancellationToken token) =>
        operations.Run(service => service.Technical(id, digest, token));

    public Task<bool> AcceptTechnical(Research expected, string json, CancellationToken token) =>
        operations.Run(service => service.AcceptTechnical(expected, json, token));

    public Task<string?> Snapshot(string id, string owner, CancellationToken token = default) =>
        operations.Run(service => service.Snapshot(id, owner, token));

    public Task<string?> Calculation(string id, CancellationToken token = default) =>
        operations.Run(service => service.Calculation(id, token));

    public Task<string?> SaveCalculationAsync(Research expected, string json, CancellationToken token = default) =>
        operations.Run(service => service.SaveCalculationAsync(expected, json, token));

    public Task<bool> AcceptMarket(Research expected, string digest, MarketAnalysis.Report report, CancellationToken token = default) =>
        operations.Run(service => service.AcceptMarket(expected, digest, report, token));
}
