using Simulator.Core.Replay;

namespace Simulator.Core.Exits;

public sealed record FixedExitStudy(string Name, double NetUsdtPerOriginalSignal, double NetUsdt, double DrawdownUsdt,
    double? MedianHours, ExitRetention Retention, ExitRetention RetentionStrong, int OutsideReference, int CutoffCensored,
    IReadOnlyList<ResearchedTrade> Trades, IReadOnlyList<ReplayEquityPoint> EquityCurve);
