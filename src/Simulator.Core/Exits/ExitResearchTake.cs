using Simulator.Core.Replay;

namespace Simulator.Core.Exits;

public sealed record ExitResearchTake(string Id, string Kind, double? Profit = null, PartialExitOptions? Partial = null,
    string? Filter = null);
