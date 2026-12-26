namespace Simulator.Persistence.CandleHistory;

internal delegate ValueTask<CandleBlock?> LoadBlock(BlockKey key, long weight, bool latest, CancellationToken token);
