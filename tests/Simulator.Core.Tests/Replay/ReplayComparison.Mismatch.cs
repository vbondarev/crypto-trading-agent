using Simulator.Core.Replay;
using Simulator.Core.Tests.Fixtures;
using Xunit;

namespace Simulator.Core.Tests.Replay;

internal static partial class ReplayComparison
{
    internal sealed class Mismatch(long time, string message) : Xunit.Sdk.XunitException(message)
    {
        internal long Time { get; } = time;
    }
}
