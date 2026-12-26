using Simulator.Application.Storage.News;
using Simulator.Application.Studies;

namespace Simulator.Application.Storage.Repositories;

using Research = Simulator.Contracts.Studies.Research;

internal interface IResearchReports : IResearchJournal
{
    Task<NewsSelection> SelectNewsAsync(string symbol, CancellationToken token,
        Guid? runId = null);

    Task<string?> Snapshot(string id, string owner, CancellationToken token = default);

    Task<string?> Calculation(string id, CancellationToken token = default);

    Task<string?> SaveCalculationAsync(Research expected, string json, CancellationToken token = default);

    Task<bool> AcceptMarket(Research expected, string digest, MarketAnalysis.Report report, CancellationToken token = default);

    Task<PinnedNews?> News(string id, CancellationToken token);

    Task<NewsSelection.Request?> RequestAsync(string run, CancellationToken token);

    Task<PinnedNews?> WithRequestAsync(Research run, NewsSelection.Request proposed,
        Func<NewsSelection.Request, Task<PinnedNews?>> collect, CancellationToken token);

    Task<PinnedNews?> PinNews(Research run, string sources, string[] evidence, string[] events, ProjectSource[] directory, string report, CancellationToken token, NewsSelection? selection = null, Publication.SeriesMatch[]? series = null);
}
