namespace Simulator.DatabaseHosting.Extensions;

internal sealed class ScopedReservations(ScopedOperation<IPageReservations> operations) : IPageReservations
{
    public Task<(PageReservation? Lease, List<Minute> Bars, bool Busy)> Reserve(
        string symbol, int minutes, long from, long to, HashSet<long> attempted, CancellationToken token) =>
        operations.Run(service => service.Reserve(symbol, minutes, from, to, attempted, token));

    public Task<HashSet<long>?> Publish(string symbol, PageReservation lease, List<Minute> bars, CancellationToken token) =>
        operations.Run(service => service.Publish(symbol, lease, bars, token));

    public Task Release(Guid id, CancellationToken token) =>
        operations.Run(service => service.Release(id, token));
}
