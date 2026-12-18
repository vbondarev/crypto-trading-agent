using Simulator.Core.Replay;
using Simulator.Core.Signals;

namespace Simulator.Core.Exits;

public sealed record FixedExitStudy(string Name, double NetUsdtPerOriginalSignal, double NetUsdt, double DrawdownUsdt,
    double? MedianHours, ExitRetention Retention, ExitRetention RetentionStrong, int OutsideReference, int CutoffCensored,
    IReadOnlyList<ResearchedTrade> Trades, IReadOnlyList<ReplayEquityPoint> EquityCurve);
