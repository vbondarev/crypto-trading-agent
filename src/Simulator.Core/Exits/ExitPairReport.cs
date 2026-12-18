using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Core.Exits;

public sealed record ExitPairReport(string Id, string EntryId, string? SelectedOnTraining, ExitResearchValidation Validation,
    IReadOnlyDictionary<string, IReadOnlyList<ExitCandidateSummary>> Windows);
