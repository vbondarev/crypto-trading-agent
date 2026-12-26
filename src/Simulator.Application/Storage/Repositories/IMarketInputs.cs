using Simulator.Application.Storage.CandleHistory;

namespace Simulator.Application.Storage.Repositories;

internal interface IMarketInputs
{
    Task<Minute[]> PinHours(string id, string symbol, long edge, Minute[] rows, CancellationToken token = default, CandleMetrics? metrics = null);

    Task<Minute[]?> Hours(string id, string symbol, long edge, CancellationToken token, CandleMetrics? metrics = null);

    Task<List<MarketPageStamp>> Fingerprints(string id, string symbol, CancellationToken token);

    Task<List<Minute>> Earlier(string id, string symbol, CancellationToken token = default, CandleMetrics? metrics = null);
}
