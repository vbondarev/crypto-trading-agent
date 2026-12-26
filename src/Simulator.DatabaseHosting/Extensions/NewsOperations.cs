using Simulator.Application.Storage.News;

namespace Simulator.DatabaseHosting.Extensions;

internal sealed class NewsOperations(IServiceScopeFactory scopes) : INewsStorage
{
    private readonly ScopedOperation<INewsStorage> operations = new(scopes);

    public Task<long[]> NewsDaysAsync(Guid revision, long start, long end, CancellationToken token) =>
        operations.Run(service => service.NewsDaysAsync(revision, start, end, token));

    public Task<long?> NewsEpochAsync(Guid revision, long selection, CancellationToken token) =>
        operations.Run(service => service.NewsEpochAsync(revision, selection, token));

    public Task<NewsDay?> ReadDayAsync(Guid revision, long epoch, long day,
        Func<long, bool> tryReserve, Func<CancellationToken, Task> enterDirect, CancellationToken token) =>
        operations.Run(service => service.ReadDayAsync(revision, epoch, day, tryReserve, enterDirect, token));

    public Task<long?> RecordDayAsync(Guid revision, long selection, NewsDay data, CancellationToken token) =>
        operations.Run(service => service.RecordDayAsync(revision, selection, data, token));
}
