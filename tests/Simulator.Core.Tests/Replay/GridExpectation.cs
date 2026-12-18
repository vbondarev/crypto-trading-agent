using System.Text.Json;
using Simulator.Core.Replay;
using Simulator.Core.Tests.Fixtures;

namespace Simulator.Core.Tests.Replay;

internal sealed record GridExpectation(SeriesResult Series, GridEvent[] Events)
{
    internal static GridExpectation Read(string path) =>
        JsonSerializer.Deserialize<GridExpectation>(File.ReadAllBytes(path), S01Fixture.Json)!;
}
