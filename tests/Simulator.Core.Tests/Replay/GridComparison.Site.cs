using System.Text.Json;
using Simulator.Core.Replay;
using Simulator.Core.Tests.Fixtures;

namespace Simulator.Core.Tests.Replay;

internal static partial class GridComparison
{
    private readonly record struct Site(long Time, string Label = "");
}
