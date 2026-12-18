using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Core.Exits;

public sealed record ExitMatrixRow(string Pair, string Window, string Case, string Take, string Protection,
    int RawSignals, ExitCandidateSummary? Summary, ExitResearchValidation? Validation)
{
    public ExitResearchTake? TakeWithoutValidation { get; init; }
    public ExitResearchProtection? ProtectionWithoutValidation { get; init; }
}
