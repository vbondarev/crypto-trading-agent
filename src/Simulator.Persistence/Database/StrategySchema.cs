using Microsoft.EntityFrameworkCore;

namespace Simulator.Persistence.Database;

internal static class StrategySchema
{
    // История EF не отражает изменение колонок и эффективных прав в PostgreSQL.
    // Сверяем физические таблицы с моделью до перехода с Init и при запуске служб.
    internal static async Task RequireAsync(ResearchDb db, bool previous, CancellationToken token)
    {
        string[] sources = ["research_runs", "research_parameters", "accounts", "instruments"];
        string[] tables = previous ? sources : [.. sources, "strategy_versions", "strategy_attempts", "strategy_empty"];
        var columns = await db.Database.SqlQuery<string>($"""
            SELECT concat_ws('|',c.relname,a.attname,format_type(a.atttypid,a.atttypmod),a.attnotnull::text) AS "Value"
            FROM pg_class c JOIN pg_attribute a ON c.oid=a.attrelid
            WHERE c.relnamespace='public'::regnamespace AND c.relkind='r' AND a.attnum>0 AND NOT a.attisdropped
              AND c.relname::text=ANY({tables}) AND has_table_privilege('research_app',c.oid,'SELECT')
            """).ToListAsync(token);
        var expected = db.Model.GetRelationalModel().Tables.Where(t => tables.Contains(t.Name))
            .SelectMany(t => t.Columns.Select(c => $"{t.Name}|{c.Name}|{c.StoreType}|{(c.IsNullable ? "false" : "true")}"));
        if (!columns.ToHashSet(StringComparer.Ordinal).SetEquals(expected))
        {
            throw new InvalidOperationException("Несовместимые столбцы или права чтения реестра и исследований.");
        }
        if (!previous && !await db.Database.SqlQueryRaw<bool>(Guarantees).SingleAsync(token))
        {
            throw new InvalidOperationException("Несовместимые ограничения или права записи реестра стратегий.");
        }
    }

    // В модели нет сведений о фактических грантах, действительности индекса и проверке FK на старых строках.
    private const string Guarantees = """
        WITH registry AS (
            SELECT oid, relname FROM pg_class WHERE relnamespace='public'::regnamespace
                AND relname IN ('strategy_versions','strategy_attempts','strategy_empty')
        ), required_keys(t,definition) AS (VALUES
            ('strategy_versions','PRIMARY KEY (account_id, id)'),
            ('strategy_versions','FOREIGN KEY (account_id) REFERENCES accounts(id)'),
            ('strategy_versions','FOREIGN KEY (account_id, parent_id) REFERENCES strategy_versions(account_id, id)'),
            ('strategy_attempts','PRIMARY KEY (id)'),
            ('strategy_attempts','FOREIGN KEY (account_id, run_id) REFERENCES research_runs(account_id, id)'),
            ('strategy_attempts','FOREIGN KEY (account_id, version_id) REFERENCES strategy_versions(account_id, id)'),
            ('strategy_empty','PRIMARY KEY (run_id)'),
            ('strategy_empty','FOREIGN KEY (account_id, run_id) REFERENCES research_runs(account_id, id)')
        ), required_indexes(t,keys,predicate) AS (VALUES
            ('strategy_versions','account_id,fingerprint',''),
            ('strategy_attempts','account_id,version_id','finished_at IS NULL'),
            ('strategy_attempts','account_id,version_id,conditions_key','completed')
        )
        SELECT NOT EXISTS (
            SELECT FROM registry r WHERE NOT has_table_privilege('research_app',r.oid,'INSERT')
                OR has_table_privilege('research_app',r.oid,'UPDATE,DELETE,TRUNCATE,TRIGGER,REFERENCES')
        ) AND NOT EXISTS (
            SELECT FROM registry r JOIN pg_attribute a ON a.attrelid=r.oid
            WHERE a.attnum>0 AND NOT a.attisdropped AND
                has_column_privilege('research_app',r.oid,a.attnum,'UPDATE') IS DISTINCT FROM
                ((r.relname='strategy_versions' AND a.attname='built') OR
                 (r.relname='strategy_attempts' AND a.attname IN ('expires_at','finished_at','outcome','completed')))
        ) AND EXISTS (
            SELECT FROM pg_constraint WHERE conrelid=to_regclass('public.strategy_attempts')
                AND conname='strategy_outcome' AND contype='c' AND convalidated
        ) AND NOT EXISTS (
            SELECT * FROM required_keys EXCEPT
            SELECT r.relname::text,pg_get_constraintdef(k.oid) FROM registry r JOIN pg_constraint k ON k.conrelid=r.oid
            WHERE k.convalidated AND NOT k.condeferrable
        ) AND NOT EXISTS (
            SELECT * FROM required_indexes EXCEPT
            SELECT r.relname::text,
                (SELECT string_agg(pg_get_indexdef(i.indexrelid,n,true),',' ORDER BY n)
                 FROM generate_series(1,i.indnkeyatts) n),
                trim(both '()' from coalesce(pg_get_expr(i.indpred,r.oid),''))
            FROM registry r JOIN pg_index i ON i.indrelid=r.oid
            WHERE i.indisunique AND i.indisvalid AND i.indisready
        ) AS "Value"
        """;
}
