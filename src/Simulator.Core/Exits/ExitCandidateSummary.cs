using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Core.Exits;

public sealed record ExitCandidateSummary(string Case, string Take, string Protection, ReplayOptions Engine, int RawSignals,
    double NetUsdt, double NetPerSignalUsdt, double DrawdownUsdt, double MaxNotionalUsdt, double WorstTradeUsdt,
    double AdverseMarkUsdt, int Closed, int Open, int Missed, int PullUpCancellations, int AmbiguousEntries,
    int RejectedEntrySignals, int RejectedTakeLevels, int PartialFills, int Stops, int EarlyStops, int BreakEvenExits,
    double FeesUsdt, double FundingUsdt, double? MedianHours, int BlockedTakeProfitSignals, int StopExitsAfterBlockedTakeProfit,
    ExitRetention Retention, ExitRetention StrongRetention, bool RiskPass, IReadOnlyList<string> RiskBreaches,
    IReadOnlyDictionary<string, SignalStageCoverage> SignalCoverage, bool SignalCoveragePass, bool RetentionPass);
