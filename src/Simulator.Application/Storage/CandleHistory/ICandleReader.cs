namespace Simulator.Application.Storage.CandleHistory;

internal interface ICandleReader
{
    IAsyncEnumerable<Minute> Read(string symbol, long from, long to, long revision, CancellationToken token,
        long? end = null, long? decision = null, int minutes = 1);
}
