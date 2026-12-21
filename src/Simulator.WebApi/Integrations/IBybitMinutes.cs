namespace Simulator.WebApi.Integrations;

internal interface IBybitMinutes
{
    Task<long> Listing(string symbol, CancellationToken token);

    Task<List<Minute>> Page(string symbol, long from, long to, CancellationToken token,
        Dictionary<long, string>? defects = null, int minutes = 1);
}
