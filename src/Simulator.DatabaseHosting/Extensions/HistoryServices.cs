namespace Simulator.DatabaseHosting.Extensions;

internal static class HistoryServices
{
    internal static void AddHistory(this IServiceCollection services)
    {
        services.AddSingleton<PreparedDatabase>();
        services.AddSingleton(sp => sp.GetRequiredService<PreparedDatabase>().Store);
        services.AddSingleton<History>();
    }

    internal static Task PrepareDatabaseAsync(this IServiceProvider services, CancellationToken token) =>
        services.GetRequiredService<PreparedDatabase>().PrepareAsync(token);

    // Барьер запуска выполняется до StartAsync и до чтения stdin.
    private sealed class PreparedDatabase(PostgresOptions options)
    {
        private ResearchStore? store;

        internal ResearchStore Store => store ?? throw new InvalidOperationException("Подключение ещё не подготовлено.");

        internal async Task PrepareAsync(CancellationToken token) =>
            store ??= new ResearchStore(await PostgresConnection.CreateAsync(options, token));
    }
}
