using Simulator.Core.Veles;

namespace Simulator.Core.Replay;

public sealed record ReplayReportOptions(double MonthlyCapUsdt = 0, double PositiveGrossShare = 0,
    ClosedBalanceRounding Rounding = ClosedBalanceRounding.Truncate, bool TrackReferenceMpu = false);
