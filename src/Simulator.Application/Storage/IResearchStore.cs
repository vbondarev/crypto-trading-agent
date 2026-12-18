using System.Text.Json;
using Simulator.Application.Studies;

namespace Simulator.Application.Storage;

using Research = Simulator.Application.Studies.Research;

internal interface IResearchStore
{
    Research? FindRequest(string key);

    Research? Read(string? id = null);

    List<Research> Archive();

    Research? Change(Research expected, Research next);

    (int Status, Research? Run) Create(string key, JsonElement body, Conditions? conditions, Func<string> archive,
        string? trace = null);
}
