using System.Text.Json;
using Simulator.Core.History;

namespace Simulator.Core.Replay;

public sealed record LoadedReplayHistory(HistoricalData Data, JsonElement Instrument, HistoryWindow Window, bool CandleCacheHit)
{
    public IReadOnlyList<TradeTickBatch> TradeTicks { get; init; } = [];
}
