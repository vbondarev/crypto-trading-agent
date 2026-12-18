using System.Globalization;

namespace Simulator.Core.History;

public readonly record struct TradeTickBatch(long StartMs, IReadOnlyList<TradeTick> Trades);
