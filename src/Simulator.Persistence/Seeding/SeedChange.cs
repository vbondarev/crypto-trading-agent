using System.Text.Json.Nodes;

namespace Simulator.Persistence.Seeding;

internal sealed record SeedChange(string Key, string[] Fields, JsonObject Values, JsonObject Payload)
{
    internal bool Insert => Fields.Length == 0;
}
