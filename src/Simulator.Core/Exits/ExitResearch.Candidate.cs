using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Core.Exits;

public static partial class ExitResearch
{
    private sealed record Candidate(string Id, ExitResearchTake Take, ExitResearchProtection? Protection);
}
