using Microsoft.EntityFrameworkCore;

namespace Simulator.Persistence.Database;

internal static class DatabaseAccess
{
    internal static Task<long> ReadNewsEpochAsync(ResearchDb db, Guid revision, CancellationToken token) =>
        db.Database.SqlQuery<long>($"""
            SELECT generation AS "Value" FROM news_epochs WHERE revision={revision}
            """).SingleOrDefaultAsync(token);

    internal static Task<bool> DirectoryReadyAsync(ResearchDb db, CancellationToken token) =>
        db.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS (SELECT FROM init_state WHERE id=1 AND ready) AS "Value"
            """).SingleAsync(token);

    internal static async Task MigrateAsync(string connection, CancellationToken token = default)
    {
        await using var db = new ResearchDb(connection);
        // Служебная блокировка охватывает проверку и создание схемы вместе с историей EF.
        await db.Database.OpenConnectionAsync(token);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_lock(219, 1)", token);
        try
        {
            await CheckHistoryAsync(db, token, allowEmpty: true);
            await db.Database.MigrateAsync(token);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_unlock(219, 1)", CancellationToken.None);
        }
    }

    internal static async Task CheckHistoryAsync(ResearchDb db, CancellationToken token, bool allowEmpty = false)
    {
        var applied = (await db.Database.GetAppliedMigrationsAsync(token)).ToArray();
        var known = db.Database.GetMigrations().ToArray();
        // Только мигратор может начать с пустой базы. Повтор требует точного совпадения истории.
        if (applied.Length == 0 && allowEmpty)
        {
            var exists = await db.Database.SqlQueryRaw<bool>("""
                SELECT (EXISTS (
                    SELECT FROM pg_catalog.pg_class
                    WHERE relnamespace='public'::regnamespace AND relkind NOT IN ('i','I')
                        AND NOT (relkind='r' AND relname='__EFMigrationsHistory'))
                    OR EXISTS (SELECT FROM pg_catalog.pg_proc WHERE pronamespace='public'::regnamespace)
                    OR EXISTS (SELECT FROM pg_catalog.pg_type WHERE typnamespace='public'::regnamespace
                        AND typtype IN ('d','e','r','m'))) AS "Value"
                """).SingleAsync(token);
            if (!exists)
            {
                return;
            }
        }
        else if (applied.Length > 0 && applied.SequenceEqual(known))
        {
            return;
        }

        throw new InvalidOperationException("Несовместимая история миграций. Проверьте версию схемы и целевую БД.");
    }
}
