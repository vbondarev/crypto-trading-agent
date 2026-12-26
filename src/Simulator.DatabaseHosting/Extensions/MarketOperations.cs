namespace Simulator.DatabaseHosting.Extensions;

internal sealed class MarketOperations(IServiceScopeFactory scopes) : IMarketInputs
{
    private readonly ScopedOperation<IMarketInputs> operations = new(scopes);

    public Task<Minute[]> PinHours(string id, string symbol, long edge, Minute[] rows, CancellationToken token = default, CandleMetrics? metrics = null) =>
        operations.Run(service => service.PinHours(id, symbol, edge, rows, token, metrics));

    public Task<Minute[]?> Hours(string id, string symbol, long edge, CancellationToken token, CandleMetrics? metrics = null) =>
        operations.Run(service => service.Hours(id, symbol, edge, token, metrics));

    public Task<List<MarketPageStamp>> Fingerprints(string id, string symbol, CancellationToken token) =>
        operations.Run(service => service.Fingerprints(id, symbol, token));

    public Task<List<Minute>> Earlier(string id, string symbol, CancellationToken token = default, CandleMetrics? metrics = null) =>
        operations.Run(service => service.Earlier(id, symbol, token, metrics));
}
