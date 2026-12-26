using Microsoft.Extensions.DependencyInjection;
using Simulator.Application.Storage.CandleHistory;
using Simulator.DatabaseHosting.Extensions;
using Simulator.Contracts.Diagnostics;
using Simulator.WebApi.Integrations;

namespace Simulator.Postgres.Tests;

internal sealed class TestStores : IDisposable
{
    private readonly ServiceProvider provider;
    private readonly IServiceScope scope;

    internal TestStores(string connection, ICandleCache? cache = null)
    {
        Contexts = new(connection);
        var services = new ServiceCollection();
        services.AddStorage(_ => connection);
        if (cache != null)
        {
            services.AddSingleton(cache);
        }
        services.AddSingleton<TestResearch>();
        services.AddSingleton<TestNews>();
        provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        scope = provider.CreateScope();
    }

    internal AsyncServiceScope CreateScope() => provider.CreateAsyncScope();

    internal TestContexts Contexts { get; }
    internal TestResearch Research => provider.GetRequiredService<TestResearch>();
    internal MarketOperations Market => provider.GetRequiredService<MarketOperations>();
    internal TestNews News => provider.GetRequiredService<TestNews>();
    internal NewsOperations Archive => provider.GetRequiredService<NewsOperations>();
    internal CandleReader Reader => provider.GetRequiredService<CandleReader>();
    internal HistoryPreparation Preparation => provider.GetRequiredService<HistoryPreparation>();
    internal HistoryImporter Importer => provider.GetRequiredService<HistoryImporter>();
    internal IPageReservations Reservations => provider.GetRequiredService<ScopedReservations>();
    internal IHistoryPages Pages => scope.ServiceProvider.GetRequiredService<IHistoryPages>();

    internal HistoryLoader Loader(IBybitMinutes market, string? postgresSpacePath, ResearchJournal? log = null) =>
        new(Reader, Preparation, Reservations, market, postgresSpacePath, log);

    public void Dispose()
    {
        scope.Dispose();
        provider.Dispose();
    }
}
