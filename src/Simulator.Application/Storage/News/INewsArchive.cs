using Simulator.Application.Studies;

namespace Simulator.Application.Storage.News;

// Only the publisher protocol is delegated. Cache keys, loaders and committed values stay private.
internal interface INewsArchive
{
    Task<bool> CurrentAsync(NewsSelection selection, NewsChannel channel, CancellationToken token);
    Task<NewsDay?> RangeAsync(NewsSelection selection, NewsChannel channel, long start, long end, CancellationToken token);
    Task<NewsDay?> RangeAsync(NewsSelection selection, NewsChannel channel, long start, long end,
        bool forAcquisition, CancellationToken token);
    Task<long?> RecordAsync(NewsSelection selection, NewsChannel channel, NewsDay data, CancellationToken token);
    Task<Publication.Coverage> AcquireAsync(NewsSelection selection, NewsChannel channel, long from, long until,
        Func<NewsSelection, NewsChannel, long, long, CancellationToken, Task<Publication.Coverage>> fetch, CancellationToken token);
}
