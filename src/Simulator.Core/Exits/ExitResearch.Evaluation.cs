using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Core.Exits;

public static partial class ExitResearch
{
    private sealed record Evaluation(Candidate Candidate, ReplayOptions Engine, ReplayWithValues Replay,
        Dictionary<string, SignalStageCoverage> Coverage)
    {
        internal IReadOnlyList<ResearchedTrade> Trades { get; set; } = [];
    }
}
