namespace Simulator.Application.Storage.CandleHistory;

internal interface IHistoryReader
{
    IAsyncEnumerable<Minute> Stream(string symbol, int minutes, long from, long to, long revision,
        CancellationToken token);

    Task<long> Revision(CancellationToken token = default);
}
