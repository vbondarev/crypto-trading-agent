using Simulator.Application.Storage.News;
using Simulator.Application.Storage.Repositories;
using Simulator.Application.Studies;
using Simulator.Contracts.Studies;
using Simulator.DatabaseHosting.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace Simulator.Postgres.Tests;

internal sealed class TestNews(IServiceScopeFactory scopes) : IResearchNews
{
    private readonly ScopedOperation<IResearchNews> operations = new(scopes);

    public Task<NewsSelection> SelectNewsAsync(string symbol, CancellationToken token,
        Guid? runId = null) =>
        operations.Run(service => service.SelectNewsAsync(symbol, token, runId));

    public Task<PinnedNews?> News(string id, CancellationToken token) =>
        operations.Run(service => service.News(id, token));

    public Task<NewsSelection.Request?> RequestAsync(string run, CancellationToken token) =>
        operations.Run(service => service.RequestAsync(run, token));

    public Task<PinnedNews?> WithRequestAsync(Research run, NewsSelection.Request proposed,
        Func<NewsSelection.Request, Task<PinnedNews?>> collect, CancellationToken token) =>
        operations.Run(service => service.WithRequestAsync(run, proposed, collect, token));

    public Task<PinnedNews?> PinNews(Research run, string sources, string[] evidence, string[] events, ProjectSource[] directory, string report, CancellationToken token, NewsSelection? selection = null, Publication.SeriesMatch[]? series = null) =>
        operations.Run(service => service.PinNews(run, sources, evidence, events, directory, report, token, selection, series));
}
