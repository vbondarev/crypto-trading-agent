using System.Text.Json;

namespace Simulator.Core;

public sealed record LoadedReplayHistory(HistoricalData Data, JsonElement Instrument, HistoryWindow Window, bool CandleCacheHit)
{
    public IReadOnlyList<TradeTickBatch> TradeTicks { get; init; } = [];
}
