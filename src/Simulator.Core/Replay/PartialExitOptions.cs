namespace Simulator.Core.Replay;

public sealed record PartialExitOptions(TakeProfitLevel[] Takes, BreakEvenOptions? BreakEven = null);
