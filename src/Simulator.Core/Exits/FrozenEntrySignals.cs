namespace Simulator.Core.Exits;

public sealed record FrozenEntrySignals(string EntryId, string Sha256, IReadOnlyList<long> Times);
