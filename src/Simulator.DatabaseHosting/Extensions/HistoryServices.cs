using Simulator.Persistence.CandleHistory;
using Simulator.Persistence.Database;
using Simulator.Persistence.Repositories;

namespace Simulator.DatabaseHosting.Extensions;

internal static class HistoryServices
{
    internal static void AddHistory(this IServiceCollection services)
    {
        services.AddSingleton<PreparedDatabase>();
        services.AddSingleton(sp => sp.GetRequiredService<PreparedDatabase>().Contexts);
        services.AddSingleton<ResearchStore>();
        services.AddSingleton<History, PostgresHistory>();
        services.AddSingleton<IResearchFeed>(sp => sp.GetRequiredService<ResearchStore>());
        services.AddSingleton<IResearchJournal>(sp => sp.GetRequiredService<ResearchStore>());
        services.AddSingleton<IResearchStore>(sp => sp.GetRequiredService<ResearchStore>());
        services.AddSingleton<INewsStorage, PublicNewsStore>();
        services.AddSingleton<IResearchNews, ResearchNewsStore>();
        services.AddSingleton<IMarketInputs, MarketInputStore>();
        services.AddSingleton<IResearchReports>(sp => sp.GetRequiredService<ResearchStore>());
    }

    internal static Task PrepareDatabaseAsync(this IServiceProvider services, CancellationToken token) =>
        services.GetRequiredService<PreparedDatabase>().PrepareAsync(token);

    internal static async Task RequireDirectoryAsync(this IServiceProvider services, CancellationToken token)
    {
        await using var db = services.GetRequiredService<ResearchDbFactory>().Open();
        if (!await DatabaseAccess.DirectoryReadyAsync(db, token))
        {
            throw new InvalidSetting("Postgres", "не завершена инициализация справочников");
        }
    }

    // Барьер запуска выполняется до StartAsync и до чтения stdin.
    private sealed class PreparedDatabase(PostgresOptions options)
    {
        private ResearchDbFactory? contexts;

        internal ResearchDbFactory Contexts => contexts ?? throw new InvalidOperationException("Подключение ещё не подготовлено.");

        internal async Task PrepareAsync(CancellationToken token) =>
            contexts ??= new ResearchDbFactory(await PostgresConnection.CreateAsync(options, token));
    }
}
