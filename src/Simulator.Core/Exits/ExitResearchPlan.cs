using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Core.Exits;

public sealed record ExitResearchPlan(long ValidationStartMs, IReadOnlyList<ExitResearchPair> Pairs,
    IReadOnlyList<ExitResearchTake> TakeProfits, IReadOnlyList<ExitResearchProtection> Protections,
    IReadOnlyDictionary<string, SignalCondition[][]> Filters, ExitResearchRules Rules);
