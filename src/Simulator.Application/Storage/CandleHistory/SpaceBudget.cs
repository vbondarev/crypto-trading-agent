namespace Simulator.Application.Storage.CandleHistory;

internal static class SpaceBudget
{
    public static string? Check(long remaining, long databaseFree, long temporaryFree, bool shared)
    {
        // Бюджет на строку включает JSON, индекс и версии прогресса. Отдельно резерв под WAL и сортировку.
        const long mb = 1024 * 1024;
        var database = remaining * 1024 + 8 * mb;
        var temporary = Math.Min(remaining * 64, 128 * mb) + 4 * mb;
        string? Deficit(string volume, long required, long free)
        {
            var need = (required + mb - 1) / mb;
            var have = free / mb;
            return need > have ? $"{volume}: требуется {need} МиБ, доступно {have} МиБ. Освободите ещё {need - have} МиБ." : null;
        }

        return shared ? Deficit("База и временные файлы", database + temporary, databaseFree)
            : Deficit("База", database, databaseFree) ?? Deficit("Временные файлы", temporary, temporaryFree);
    }
}
