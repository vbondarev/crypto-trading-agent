using Simulator.Core.Indicators;
using Simulator.Core.Replay;

namespace Simulator.Core.History;

public readonly record struct HistoryBar(Candle Prices, double Volume = 0, double Turnover = 0);
