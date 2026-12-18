using Simulator.Core.Veles;

namespace Simulator.Core.Replay;

public sealed record ReplayReport(SeriesResult Replay, ReplayStatistics Statistics, IReadOnlyList<ReplayTradeStatistics> Trades,
    IReadOnlyList<long> EntrySignals, long StartMs, long EndMs, InstrumentRules Instrument, ReplayOptions Options,
    IReadOnlyList<ReplayAddProtection> RejectedAddProtections, IReadOnlyList<ReplayEquityPoint> EquityCurve)
{
    public IReadOnlyList<GridEvent>? TickTrace { get; init; }
}
