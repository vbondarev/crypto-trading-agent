using Simulator.Persistence.CandleHistory;
using Simulator.Persistence.Repositories;

namespace Simulator.DatabaseHosting.Extensions;

internal static class HistoryServices
{
    internal static void AddHistory(this IServiceCollection services)
    {
        services.AddSingleton<PreparedDatabase>();
        services.AddSingleton(sp => sp.GetRequiredService<PreparedDatabase>().Store);
        services.AddSingleton<History, PostgresHistory>();
        services.AddSingleton<IResearchFeed>(sp => sp.GetRequiredService<ResearchStore>());
        services.AddSingleton<IResearchJournal>(sp => sp.GetRequiredService<ResearchStore>());
        services.AddSingleton<IResearchStore>(sp => sp.GetRequiredService<ResearchStore>());
        services.AddSingleton<INewsStorage>(sp => sp.GetRequiredService<ResearchStore>());
        services.AddSingleton<IMarketInputs>(sp => sp.GetRequiredService<ResearchStore>());
        services.AddSingleton<IResearchReports>(sp => sp.GetRequiredService<ResearchStore>());
    }

    internal static Task PrepareDatabaseAsync(this IServiceProvider services, CancellationToken token) =>
        services.GetRequiredService<PreparedDatabase>().PrepareAsync(token);

    internal static async Task RequireDirectoryAsync(this IServiceProvider services, CancellationToken token)
    {
        var store = services.GetRequiredService<ResearchStore>();
        if (!await store.DirectoryReadyAsync(token))
        {
            throw new InvalidSetting("Postgres", "не завершена инициализация справочников");
        }
    }

    // Барьер запуска выполняется до StartAsync и до чтения stdin.
    private sealed class PreparedDatabase(PostgresOptions options)
    {
        private ResearchStore? store;

        internal ResearchStore Store => store ?? throw new InvalidOperationException("Подключение ещё не подготовлено.");

        internal async Task PrepareAsync(CancellationToken token) =>
            store ??= new ResearchStore(await PostgresConnection.CreateAsync(options, token));
    }
}
