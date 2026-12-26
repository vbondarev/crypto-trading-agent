namespace Simulator.Application.Storage.CandleHistory;

internal interface ICandleCache
{
    bool Enabled { get; }
    ValueTask<CandleBlock?> Read(BlockKey key, long weight, Func<CancellationToken, ValueTask<CandleBlock?>> load, CancellationToken token);
    void Invalidate(string symbol, int minutes, long opened);
}
