using Simulator.Core.Replay;

namespace Simulator.Core.Exits;

public sealed record ResearchedTrade(ClosedTrade Execution, long SignalMs, double PeakNetUsdt,
    double PeakGivebackUsdt, ReplayTradeStatistics Statistics, ExitContinuation Continuation);
