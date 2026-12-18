using Simulator.Core.Replay;

namespace Simulator.Core.History;

internal sealed record ValidatedCandleRows(HistoryBar[] Trade, Candle[] Mark);
