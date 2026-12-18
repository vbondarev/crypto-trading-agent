namespace Simulator.Core.Veles;

public sealed record VelesJournalRow(DateTimeOffset EntryMsk, DateTimeOffset? FirstFillMsk, DateTimeOffset ExitMsk,
    string Reason, string Grid, string? DisplayedNet);
