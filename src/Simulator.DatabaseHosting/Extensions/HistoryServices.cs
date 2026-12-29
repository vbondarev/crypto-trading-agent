using Microsoft.EntityFrameworkCore;
using Simulator.Persistence.CandleHistory;
using Simulator.Persistence.Database;
using Simulator.Persistence.Repositories;

namespace Simulator.DatabaseHosting.Extensions;

internal static class HistoryServices
{
    internal static void AddHistory(this IServiceCollection services)
    {
        services.AddSingleton<PreparedDatabase>();
        services.AddStorage(sp => sp.GetRequiredService<PreparedDatabase>().Connection);
    }

    internal static void AddStorage(this IServiceCollection services, Func<IServiceProvider, string> connection)
    {
        services.AddDbContext<ResearchDb>((sp, options) => options.UseNpgsql(connection(sp)));
        services.AddSingleton<CandleMetrics>();
        services.AddSingleton<LoadBlock>(sp =>
        {
            var scopes = sp.GetRequiredService<IServiceScopeFactory>();
            return async (key, weight, latest, token) =>
            {
                await using var scope = scopes.CreateAsyncScope();
                return await scope.ServiceProvider.GetRequiredService<PostgresHistoryReader>().Fill(key, weight, latest, token);
            };
        });
        services.AddSingleton<ScopedHistoryReader>();
        services.AddSingleton(sp => new CandleReader(sp.GetRequiredService<ScopedHistoryReader>(),
            sp.GetRequiredService<CandleMetrics>(), sp.GetService<ICandleCache>()));
        services.AddSingleton(sp => new HistoryPreparation(sp.GetRequiredService<ScopedHistoryReader>()));
        services.AddSingleton<ScopedOperation<IPageReservations>>();
        services.AddSingleton<ScopedReservations>();
        services.AddSingleton(sp =>
        {
            var writes = new ScopedOperation<ICandleWriter>(sp.GetRequiredService<IServiceScopeFactory>());
            return new HistoryImporter((bars, token) => writes.Run(writer => writer.SaveBars(bars, token)));
        });
        services.AddSingleton<MarketOperations>();
        services.AddSingleton<NewsOperations>();
        services.AddSingleton<ScopedOperation<IResearchJournal>>();
        services.AddSingleton<ScopedOperation<IResearchFeed>>();
        services.AddScoped<PostgresHistoryReader>();
        services.AddScoped<IHistoryReader>(sp => sp.GetRequiredService<PostgresHistoryReader>());
        services.AddScoped<ICandleWriter, PostgresCandleWriter>();
        services.AddScoped<IHistoryPages, PostgresHistoryPages>();
        services.AddScoped<IPageReservations, PostgresPageReservations>();
        services.AddScoped<ResearchStore>();
        services.AddScoped<Simulator.Application.Studies.StrategySearch.IStrategyRegistry, StrategyRegistry>();
        services.AddScoped<IResearchFeed>(sp => sp.GetRequiredService<ResearchStore>());
        services.AddScoped<IResearchJournal>(sp => sp.GetRequiredService<ResearchStore>());
        services.AddScoped<IResearchStore>(sp => sp.GetRequiredService<ResearchStore>());
        services.AddScoped<INewsStorage, PublicNewsStore>();
        services.AddScoped<IResearchNews, ResearchNewsStore>();
        services.AddScoped<IMarketInputs, MarketInputStore>();
        services.AddScoped<IResearchReports>(sp => sp.GetRequiredService<ResearchStore>());
    }

    internal static Task PrepareDatabaseAsync(this IServiceProvider services, CancellationToken token) =>
        services.GetRequiredService<PreparedDatabase>().PrepareAsync(token);

    internal static string? DatabaseStartupDiagnostic(Exception error) => NewsWriterSchema.StartupDiagnostic(error);

    internal static async Task RequireDirectoryAsync(this IServiceProvider services, CancellationToken token)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ResearchDb>();
        await DatabaseAccess.RequireNewsWriterAsync(db, token);
        await DatabaseAccess.RequireRegistryAsync(db, token);
        if (!await DatabaseAccess.DirectoryReadyAsync(db, token))
        {
            throw new InvalidSetting("Postgres", "не завершена инициализация справочников");
        }
    }

    // Барьер запуска выполняется до StartAsync и до чтения stdin.
    private sealed class PreparedDatabase(PostgresOptions options)
    {
        private string? connection;

        internal string Connection => connection ?? throw new InvalidOperationException("Подключение ещё не подготовлено.");

        internal async Task PrepareAsync(CancellationToken token) =>
            connection ??= await PostgresConnection.CreateAsync(options, token);
    }
}
