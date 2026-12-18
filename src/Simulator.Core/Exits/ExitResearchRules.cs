using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Core.Exits;

public sealed record ExitResearchRules(int ReferenceHorizonMinutes, double StrongReferencePeakUsdt, double LossLimitUsdt,
    double DrawdownLimitUsdt, double MeanGivebackLimitUsdt, double StrongMedianMissedLimitUsdt, int MinimumStrongObservations);
