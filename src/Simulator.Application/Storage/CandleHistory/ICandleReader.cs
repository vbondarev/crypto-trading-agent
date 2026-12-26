namespace Simulator.Application.Storage.CandleHistory;

internal interface ICandleReader
{
    bool Cached { get; }

    IAsyncEnumerable<Minute> Read(string symbol, long from, long to, long revision, CancellationToken token,
        long? end = null, long? decision = null, int minutes = 1);
}
