using Simulator.Core.History;

namespace Simulator.Core.Tests.Fixtures;

internal sealed partial record MoneyFixture
{
    internal sealed record TickMinuteInput(long StartMs, double Volume, TradeTick[] Ticks);
}
