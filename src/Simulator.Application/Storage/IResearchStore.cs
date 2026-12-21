using System.Text.Json;
using Simulator.Application.Studies;

namespace Simulator.Application.Storage;

using Research = Simulator.Application.Studies.Research;

internal interface IResearchStore : IResearchJournal
{
    Task<Research?> FindRequest(string key, CancellationToken token = default);

    Task<List<Research>> Archive(string owner, CancellationToken token = default);

    Task<(int Status, Research? Run)> Create(string key, JsonElement body, Conditions? conditions, Func<CancellationToken, Task<string>> archive,
        string? trace = null, string? owner = null, Guid profile = default, CancellationToken token = default);

    Task<Research?> Latest(string owner, CancellationToken token = default);
}
