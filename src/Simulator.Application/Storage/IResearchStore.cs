using System.Text.Json;
using Simulator.Application.Studies;

namespace Simulator.Application.Storage;

using Research = Simulator.Application.Studies.Research;

internal interface IResearchStore
{
    Research? FindRequest(string key);

    Research? Read(string? id = null);

    List<Research> Archive(string? owner = null);

    Research? Change(Research expected, Research next);

    (int Status, Research? Run) Create(string key, JsonElement body, Conditions? conditions, Func<string> archive,
        string? trace = null, string? owner = null, Guid profile = default);

    (string Owner, Guid Profile)? Access(string id);

    Research? Latest(string owner);
}
