using Simulator.Application.Storage.News;

namespace Simulator.Application.Storage.Repositories;

internal interface INewsStorage
{
    Task<long[]> NewsDaysAsync(Guid revision, long start, long end, CancellationToken token);

    Task<long?> NewsEpochAsync(Guid revision, long selection, CancellationToken token);

    Task<NewsDay?> ReadDayAsync(Guid revision, long epoch, long day,
        Func<long, bool> tryReserve, Func<CancellationToken, Task> enterDirect, CancellationToken token);

    Task<long?> RecordDayAsync(Guid revision, long selection, NewsDay data, CancellationToken token);
}
