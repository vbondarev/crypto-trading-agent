using Simulator.Core.Replay;
using Simulator.Core.Tests.Fixtures;
using Xunit;

namespace Simulator.Core.Tests.Replay;

internal static partial class ReplayComparison
{
    private sealed record Event(long Time, int Phase, string Kind, int Number, object Value);
}
