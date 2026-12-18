using System.Text.Json;
using Simulator.Core.History;
using Simulator.Core.Replay;

namespace Simulator.Core.Tests.Fixtures;

internal sealed partial record MoneyFixture
{
    internal sealed record TickMinuteInput(long StartMs, double Volume, TradeTick[] Ticks);
}
