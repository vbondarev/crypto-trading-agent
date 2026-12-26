namespace Simulator.Application.Storage.CandleHistory;

internal interface IPageReservations
{
    Task<(PageReservation? Lease, List<Minute> Bars, bool Busy)> Reserve(
        string symbol, int minutes, long from, long to, HashSet<long> attempted, CancellationToken token);

    Task<HashSet<long>?> Publish(string symbol, PageReservation lease, List<Minute> bars, CancellationToken token);

    Task Release(Guid id, CancellationToken token);
}
