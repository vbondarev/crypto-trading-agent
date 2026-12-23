using Microsoft.EntityFrameworkCore;

namespace Simulator.Application.Storage;

internal static class DatabaseAccess
{
    internal static async Task MigrateAsync(string connection, CancellationToken token = default)
    {
        await using var db = new ResearchDb(connection);
        // Служебная блокировка охватывает весь выпуск, включая создание истории EF
        // и переходы между транзакциями отдельных миграций. Подключение выделено мигратору.
        await db.Database.OpenConnectionAsync(token);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_lock(219, 1)", token);
        try
        {
            await db.CheckHistoryAsync(token, allowEmpty: true);
            await db.Database.MigrateAsync(token);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_unlock(219, 1)", CancellationToken.None);
        }
    }
}
