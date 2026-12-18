using Simulator.Core.Indicators;
using Simulator.Core.Replay;

namespace Simulator.Core.History;

public sealed record FundingCoverage(string Status, int Observed, int? Expected = null,
    int? Missing = null, int? OffCadence = null);
