using System.Text.Json;
using Simulator.Application.Storage.Repositories;
using Simulator.Application.Storage.ResearchInstructions;

namespace Simulator.Application.Studies;

using Research = Simulator.Contracts.Studies.Research;

internal sealed class ResearchService(IResearchStore store, IInstructions instructions)
{
    public Task<Research?> Read(string id, CancellationToken token) => store.Read(id, token);

    public Task<(int Status, Research? Run)> Start(string key, JsonElement body, Dictionary<string, string[]> errors, string? trace = null, string? owner = null, Guid profile = default, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128)
        {
            errors["key"] = ["Укажите ключ отправки."];
        }

        var conditions = Conditions.Parse(body, errors);
        return store.Create(key, body, errors.Count == 0 ? conditions : null, instructions.Pin, trace, owner, profile, token);
    }

    public async Task<Research?> Cancel(string id, CancellationToken token)
    {
        while (await store.Read(id, token) is { } run)
        {
            if (!run.Active || run.Cancelling)
            {
                return run;
            }

            if (await store.Change(run, run with { Cancelling = true }, token) is { } pending)
            {
                return pending;
            }
        }

        return null;
    }
}
