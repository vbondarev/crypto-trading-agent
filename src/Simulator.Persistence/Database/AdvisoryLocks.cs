using Microsoft.EntityFrameworkCore;

namespace Simulator.Persistence.Database;

// Ключи из двух int. У сессионных пар одно открытое соединение до освобождения.
// Одноаргументные bigint-ключи журнала находятся в другом пространстве PostgreSQL.
internal static class AdvisoryLocks
{
    private const int Schema = 219;
    private const int Directory = 231;
    private const int NewsEpoch = 232;
    private const int Collection = 233;
    private const int Singleton = 1;

    internal static Task LockMigrationAsync(ResearchDb db, CancellationToken token) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_advisory_lock({Schema}, {Singleton})", token);

    internal static Task UnlockMigrationAsync(ResearchDb db) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock({Schema}, {Singleton})", CancellationToken.None);

    internal static Task LockInitializationAsync(ResearchDb db, CancellationToken token) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({Schema}, {Singleton})", token);

    // Один пакет. Эксклюзивный ключ справочника берём только после блокировки таблиц.
    internal static Task LockDirectoryForSeedAsync(ResearchDb db, CancellationToken token) =>
        db.Database.ExecuteSqlAsync($"""
            SET LOCAL TIME ZONE 'UTC';
            LOCK TABLE coins, instruments, news_publishers, news_channels, project_sources,
                news_directory, init_values, init_state IN SHARE ROW EXCLUSIVE MODE;
            SELECT pg_advisory_xact_lock({Directory}, {Singleton})
            """, token);

    internal static Task LockDirectorySharedAsync(ResearchDb db, CancellationToken token) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock_shared({Directory}, {Singleton})", token);

    internal static Task LockNewsEpochAsync(ResearchDb db, Guid revision, bool shared, CancellationToken token) =>
        shared
            ? db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock_shared({NewsEpoch}, hashtext({revision}::text))", token)
            : db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({NewsEpoch}, hashtext({revision}::text))", token);

    internal static Task<bool> TryLockCollectionAsync(ResearchDb db, Guid id) =>
        db.Database.SqlQuery<bool>($"""
            SELECT pg_try_advisory_lock({Collection}, hashtext({id}::text)) AS "Value"
            """).SingleAsync(CancellationToken.None);

    internal static Task UnlockCollectionAsync(ResearchDb db, Guid id) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock({Collection}, hashtext({id}::text))", CancellationToken.None);
}
