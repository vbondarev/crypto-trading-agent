using Microsoft.EntityFrameworkCore;

namespace Simulator.Persistence.Database;

internal static class DatabaseAccess
{
    internal static async Task<long> ReadNewsEpochAsync(ResearchDb db, Guid revision, CancellationToken token) =>
        await FindNewsEpochAsync(db, revision, token) ?? 0;

    internal static Task<long?> FindNewsEpochAsync(ResearchDb db, Guid revision, CancellationToken token) =>
        db.NewsEpochs.AsNoTracking().Where(e => e.Revision == revision)
            .Select(e => (long?)e.Generation).SingleOrDefaultAsync(token);

    internal static Task RequireNewsWriterAsync(ResearchDb db, CancellationToken token) =>
        NewsWriterSchema.RequireAsync(db, token);

    internal static Task<bool> DirectoryReadyAsync(ResearchDb db, CancellationToken token) =>
        db.InitState.AnyAsync(s => s.Id == 1 && s.Ready, token);

    internal static async Task MigrateAsync(string connection, CancellationToken token = default)
    {
        await using var db = new ResearchDb(connection);
        // Служебная блокировка охватывает проверку и создание схемы вместе с историей EF.
        await db.Database.OpenConnectionAsync(token);
        await AdvisoryLocks.LockMigrationAsync(db, token);
        try
        {
            await CheckHistoryAsync(db, token, allowEmpty: true);
            await db.Database.MigrateAsync(token);
        }
        finally
        {
            await AdvisoryLocks.UnlockMigrationAsync(db);
        }
    }

    internal static async Task RequireRegistryAsync(ResearchDb db, CancellationToken token)
    {
        // Проверка каталога и минимальных прав перед запуском.
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT NOT EXISTS (
                SELECT FROM (VALUES ('strategy_versions'),('strategy_attempts'),('strategy_empty')) AS t(n)
                WHERE has_table_privilege('research_app',to_regclass('public.' || n),'SELECT') IS NOT TRUE
                   OR has_table_privilege('research_app',to_regclass('public.' || n),'INSERT') IS NOT TRUE
                   OR has_table_privilege('research_app',to_regclass('public.' || n),'UPDATE,DELETE') IS NOT FALSE
            ) AND has_column_privilege('research_app',to_regclass('public.strategy_versions'),'built','UPDATE') IS TRUE
              AND NOT EXISTS (SELECT FROM unnest(ARRAY['expires_at','finished_at','outcome','completed']) AS a(n)
                  WHERE has_column_privilege('research_app',to_regclass('public.strategy_attempts'),n,'UPDATE') IS NOT TRUE)
              AS "Value"
            """).SingleAsync(token))
        {
            throw new InvalidOperationException("Несовместимая схема или права реестра стратегий.");
        }
    }

    internal static async Task CheckHistoryAsync(ResearchDb db, CancellationToken token, bool allowEmpty = false)
    {
        var applied = (await db.Database.GetAppliedMigrationsAsync(token)).ToArray();
        var known = db.Database.GetMigrations().ToArray();
        // Единственный разрешённый переход с заполненной схемы. Инициализатору нужен полный набор.
        if (allowEmpty && applied is ["20261225190000_Init"] && known is ["20261225190000_Init", "20261229191721_StrategyRegistry"])
        {
            await RequireNewsWriterAsync(db, token);
            // Не применять миграцию поверх посторонних объектов или частичного реестра.
            if (await db.Database.SqlQueryRaw<bool>("""
                SELECT to_regclass('public.strategy_versions') IS NULL
                    AND to_regclass('public.strategy_attempts') IS NULL
                    AND to_regclass('public.strategy_empty') IS NULL
                    AND to_regclass('public.research_runs') IS NOT NULL AS "Value"
                """).SingleAsync(token))
            {
                return;
            }
        }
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
            await RequireNewsWriterAsync(db, token);
            await RequireRegistryAsync(db, token);
            return;
        }

        throw new InvalidOperationException("Несовместимая история миграций. Проверьте версию схемы и целевую БД.");
    }
}
