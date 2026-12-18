using Simulator.Core.Indicators;
using Simulator.Core.Replay;

namespace Simulator.Core.History;

public sealed record HistoryWindow(HistoryBar[] Trade, Candle[] Mark, Candle[] ExecutionTrade,
    Candle[] ExecutionMark, FundingCoverage Coverage);
