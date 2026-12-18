using System.Text.Json;
using Simulator.Application.Storage;

namespace Simulator.Application.Studies;

internal sealed class ResearchService(IResearchStore store, IInstructions instructions)
{
    public object Overview() => new { current = store.Read(), archive = store.Archive() };

    public Research? Read(string id) => store.Read(id);

    public (int Status, Research? Run) Start(string key, JsonElement body, Dictionary<string, string[]> errors, string? trace = null, string? owner = null, Guid profile = default)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128)
        {
            errors["key"] = ["Укажите ключ отправки."];
        }

        var conditions = Conditions.Parse(body, errors);
        return store.Create(key, body, errors.Count == 0 ? conditions : null, instructions.Pin, trace, owner, profile);
    }

    public Research? Cancel(string id)
    {
        while (store.Read(id) is { } run)
        {
            if (!run.Active || run.Cancelling)
            {
                return run;
            }

            if (store.Change(run, run with { Cancelling = true }) is { } pending)
            {
                return pending;
            }
        }

        return null;
    }
}
