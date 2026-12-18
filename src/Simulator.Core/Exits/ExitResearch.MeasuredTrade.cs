using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Core.Exits;

public static partial class ExitResearch
{
    private sealed record MeasuredTrade(ClosedTrade Execution, EvaluatedTrade Observations, ReplayTradeStatistics Statistics);
}
