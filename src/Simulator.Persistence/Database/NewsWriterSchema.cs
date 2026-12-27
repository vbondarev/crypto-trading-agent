using Microsoft.EntityFrameworkCore;

namespace Simulator.Persistence.Database;

internal static class NewsWriterSchema
{
    // Обе схемы имеют один ID Init. Проверяем каталог одним запросом до записи.
    // Первый отказ определяет диагностику. Только явный успех допустим, включая проверки прав с NULL.
    private const string CompatibilitySql = """
        WITH objects AS (
            SELECT to_regclass('public.news_epochs') AS epochs,
                   to_regclass('public.news_evidence') AS evidence,
                   to_regclass('public.news_facts') AS facts,
                   to_regclass('public.news_intervals') AS intervals,
                   to_regrole('research_app') AS app
        )
        SELECT CASE
            WHEN to_regclass('public.technical_results') IS NULL THEN 'technical_results'
            WHEN NOT (has_table_privilege(app, to_regclass('public.technical_results'), 'SELECT')
                  AND has_table_privilege(app, to_regclass('public.technical_results'), 'INSERT')) IS TRUE
                THEN 'technical_access'
            WHEN epochs IS NULL THEN 'epochs'
            WHEN evidence IS NULL THEN 'evidence'
            WHEN facts IS NULL THEN 'facts'
            WHEN intervals IS NULL THEN 'intervals'

            -- has_column_privilege по отсутствующему имени иначе вызовет ошибку PostgreSQL.
            WHEN NOT EXISTS (SELECT FROM pg_catalog.pg_attribute
                             WHERE attrelid = epochs AND attnum > 0 AND NOT attisdropped AND attname = 'revision')
                THEN 'revision_column'
            WHEN NOT EXISTS (SELECT FROM pg_catalog.pg_attribute
                             WHERE attrelid = epochs AND attnum > 0 AND NOT attisdropped AND attname = 'generation')
                THEN 'generation_column'

            -- Счётчик должен изменять только один писатель.
            WHEN to_regprocedure('public.news_recorded()') IS NOT NULL THEN 'function'
            WHEN EXISTS (SELECT FROM pg_catalog.pg_trigger
                         WHERE NOT tgisinternal AND tgrelid IN (evidence, facts, intervals)) THEN 'trigger'

            -- Обязательные права приложения.
            WHEN app IS NULL THEN 'role'
            WHEN has_table_privilege(app, epochs, 'SELECT') IS NOT TRUE THEN 'select'
            WHEN has_column_privilege(app, epochs, 'revision', 'INSERT') IS NOT TRUE THEN 'insert_revision'
            WHEN has_column_privilege(app, epochs, 'generation', 'INSERT') IS NOT TRUE THEN 'insert_generation'
            WHEN has_column_privilege(app, epochs, 'generation', 'UPDATE') IS NOT TRUE THEN 'update_generation'

            -- Для INSERT и UPDATE разрешены только гранты на отдельные столбцы.
            WHEN has_table_privilege(app, epochs, 'INSERT') IS NOT FALSE THEN 'table_insert'
            WHEN has_table_privilege(app, epochs, 'UPDATE') IS NOT FALSE THEN 'table_update'
            WHEN has_column_privilege(app, epochs, 'revision', 'UPDATE') IS NOT FALSE THEN 'update_revision'
            WHEN has_table_privilege(app, epochs, 'DELETE') IS NOT FALSE THEN 'delete'
            WHEN has_table_privilege(app, epochs, 'TRUNCATE') IS NOT FALSE THEN 'truncate'
            WHEN has_table_privilege(app, epochs, 'TRIGGER') IS NOT FALSE THEN 'table_trigger'
            WHEN has_table_privilege(app, epochs, 'REFERENCES') IS NOT FALSE THEN 'references'
            ELSE 'ok'
        END AS "Value"
        FROM objects
        """;

    private static readonly object Diagnostic = new();

    internal static async Task RequireAsync(ResearchDb db, CancellationToken token)
    {
        var code = await db.Database.SqlQueryRaw<string?>(CompatibilitySql).SingleAsync(token);
        if (code == "ok")
        {
            return;
        }

        // Не выводим текст БД, имена найденных триггеров или параметры подключения.
        var reason = code switch
        {
            "technical_results" => "отсутствует таблица technical_results",
            "technical_access" => "нет прав чтения или вставки в technical_results",
            "epochs" => "отсутствует таблица news_epochs",
            "evidence" => "отсутствует таблица news_evidence",
            "facts" => "отсутствует таблица news_facts",
            "intervals" => "отсутствует таблица news_intervals",
            "revision_column" => "отсутствует столбец news_epochs.revision",
            "generation_column" => "отсутствует столбец news_epochs.generation",
            "function" => "осталась функция news_recorded()",
            "trigger" => "обнаружен пользовательский триггер на таблице материалов новостей",
            "role" => "отсутствует роль research_app",
            "select" => "нет права SELECT на news_epochs",
            "insert_revision" => "нет права INSERT на news_epochs.revision",
            "insert_generation" => "нет права INSERT на news_epochs.generation",
            "update_generation" => "нет права UPDATE на news_epochs.generation",
            "table_insert" => "лишнее право INSERT на всю таблицу news_epochs",
            "table_update" => "лишнее право UPDATE на всю таблицу news_epochs",
            "update_revision" => "лишнее право UPDATE на news_epochs.revision",
            "delete" => "лишнее право DELETE на news_epochs",
            "truncate" => "лишнее право TRUNCATE на news_epochs",
            "table_trigger" => "лишнее право TRIGGER на news_epochs",
            "references" => "лишнее право REFERENCES на news_epochs",
            _ => "совместимость не подтверждена",
        };
        var section = code is "technical_results" or "technical_access" ? "технического анализа" : "версий новостей";
        var error = new InvalidOperationException($"Несовместимая схема {section} — {reason}. Требуется чистая установка.");
        error.Data[Diagnostic] = error.Message;
        throw error;
    }

    internal static string? StartupDiagnostic(Exception error) =>
        error is InvalidOperationException ? error.Data[Diagnostic] as string : null;
}
