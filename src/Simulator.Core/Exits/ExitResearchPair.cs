using Simulator.Core.Replay;

namespace Simulator.Core.Exits;

public sealed record ExitResearchPair(string Id, FrozenEntrySignals Entries, ReplayOptions Engine);
