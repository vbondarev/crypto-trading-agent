using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Simulator.Application.Storage;

internal sealed class SeedWriter(NpgsqlConnection connection, SeedTable table, JsonElement channels)
{
    private string Key => $"jsonb_build_array({string.Join(',', table.Keys.Select(key => "src." + key))})::text";
    private string Match => string.Join(" AND ", table.Keys.Select(key => $"dst.{key}=src.{key}"));
    private string Input => $"jsonb_populate_recordset(NULL::public.{table.Name}, @rows) AS src";

    // Смена адреса и других реквизитов сбрасывает допуск в триггере. Для нового
    // допуска нужна отдельная, более поздняя проверка именно этих реквизитов.
    private const string ChannelCheck = """
        (f NOT IN ('verification','checked_at','proof','automatic','limitations') OR
          ((src.publisher,src.format,src.url,src.topic,src.parameters) =
           (dst.publisher,dst.format,dst.url,dst.topic,dst.parameters)
           AND (NOT (previous.payload ? '_recheckAfter') OR
             (src.checked_at IS NOT NULL AND
              src.checked_at > coalesce((previous.payload->>'_recheckAfter')::timestamptz,'-infinity')))))
        """;

    internal async Task<SeedCounts> ApplyAsync(JsonElement rows, CancellationToken token)
    {
        // Сравниваем уже приведённые к типам PostgreSQL значения (в том числе время и jsonb).
        // Только поля, не изменённые локально после предыдущей поставки, разрешено обновлять.
        var data = rows.GetRawText();
        var changes = new Dictionary<string, List<string>>();
        var fields = table.Fields.Keys.Except(table.Keys).ToArray();
        var conflict = table.Name == "instruments"
            ? "CASE WHEN dst.id IS NULL THEN src.id >= 0 ELSE (src.exchange,src.market,src.symbol) IS DISTINCT FROM (dst.exchange,dst.market,dst.symbol) END"
            : "false";
        await using (var read = new NpgsqlCommand($"""
            SELECT {Key}, dst.{table.Keys[0]} IS NULL,
                   ARRAY(SELECT f FROM unnest(@fields) f
                         WHERE to_jsonb(dst)->f = previous.payload->f
                           AND to_jsonb(src)->f IS DISTINCT FROM previous.payload->f
                           AND {(table.Name == "news_channels" ? ChannelCheck : "true")}),
                   {conflict}
            FROM {Input}
            LEFT JOIN public.{table.Name} dst ON {Match}
            LEFT JOIN public.init_values previous ON previous.table_name=@name AND previous.row_key={Key}
            """, connection))
        {
            read.Parameters.AddWithValue("rows", NpgsqlDbType.Jsonb, data);
            read.Parameters.AddWithValue("fields", fields);
            read.Parameters.AddWithValue("name", table.Name);
            await using var reader = await read.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                var changed = reader.GetFieldValue<string[]>(2);
                var isNew = reader.GetBoolean(1);
                if (reader.GetBoolean(3))
                {
                    throw new InvalidDataException("New instruments require negative IDs and existing identities cannot change");
                }
                if (!isNew && changed.Length == 0)
                {
                    continue;
                }

                // Состав SET важен для UPDATE OF, даже когда значение поля не меняется.
                var action = isNew ? "" : string.Join(',', fields.Intersect(changed));
                if (!changes.TryGetValue(action, out var keys))
                {
                    changes[action] = keys = [];
                }
                keys.Add(reader.GetString(0));
            }
        }

        var inserted = 0;
        var updated = 0;
        foreach (var (action, keys) in changes)
        {
            var columns = string.Join(',', table.Fields.Keys);
            var changed = action.Split(',', StringSplitOptions.RemoveEmptyEntries);
            var assignments = string.Join(',', changed.Select(field => $"{field}=src.{field}"));
            var operation = action.Length == 0
                ? $"INSERT INTO public.{table.Name} ({columns}) SELECT {columns} FROM {Input} WHERE {Key}=ANY(@keys)"
                : $"UPDATE public.{table.Name} dst SET {assignments} FROM {Input} WHERE {Match} AND {Key}=ANY(@keys)";
            // Если ручное отключение совпало с новым файлом, не присваивать его поставке.
            // Меняем эталон только тех полей, которые действительно записали.
            var applied = action.Length == 0
                ? "EXCLUDED.payload"
                : "init_values.payload || (EXCLUDED.payload - @ignored)";
            var payload = "to_jsonb(src)";
            var join = "";
            var managed = changed.AsEnumerable();
            if (table.Name == "news_channels" && changed.Any(f => f is "publisher" or "format" or "url" or "topic" or "parameters"))
            {
                // Читаем результат триггера из БД, не принимая локальные значения
                // других полей (например, enabled) за результат этой поставки.
                join = $"JOIN public.news_channels dst ON {Match}";
                payload = "(to_jsonb(dst) - 'revision') || jsonb_build_object('_recheckAfter',src.checked_at)";
                applied += """
                     || jsonb_build_object('_recheckAfter', greatest(
                        (init_values.payload->>'_recheckAfter')::timestamptz,
                        (init_values.payload->>'checked_at')::timestamptz,
                        (EXCLUDED.payload->>'_recheckAfter')::timestamptz))
                    """;
                managed = managed.Concat(["verification", "checked_at", "automatic", "proof", "limitations"]);
            }
            else if (table.Name == "news_channels" && changed.Contains("checked_at"))
            {
                applied = $"({applied}) - '_recheckAfter'";
            }
            await using var command = new NpgsqlCommand($"""
                {operation};
                INSERT INTO public.init_values(table_name,row_key,payload)
                SELECT @name,{Key},{payload} FROM {Input} {join} WHERE {Key}=ANY(@keys)
                ON CONFLICT(table_name,row_key) DO UPDATE SET payload={applied};
                """, connection);
            command.Parameters.AddWithValue("rows", NpgsqlDbType.Jsonb, data);
            command.Parameters.AddWithValue("name", table.Name);
            command.Parameters.AddWithValue("keys", keys.ToArray());
            if (action.Length != 0)
            {
                command.Parameters.AddWithValue("ignored", table.Fields.Keys.Except(managed).ToArray());
            }
            if (await command.ExecuteNonQueryAsync(token) != 2 * keys.Count)
            {
                throw new InvalidDataException("Unexpected affected row count");
            }

            if (table.Name == "news_publishers" && changed.Any(f => f is "name" or "category" or "purpose" or "competence"))
            {
                await RecordPublisherResetAsync(keys, token);
            }
            if (action.Length == 0)
            {
                inserted += keys.Count;
            }
            else
            {
                updated += keys.Count;
            }
        }
        return new(inserted, updated, rows.GetArrayLength() - inserted - updated);
    }

    // news_publisher_revision сбрасывает проверку даже при поставке одного файла издателей.
    // Подтверждение из того же пакета не может повторно разрешить канал.
    private async Task RecordPublisherResetAsync(List<string> keys, CancellationToken token)
    {
        await using var command = new NpgsqlCommand("""
            UPDATE public.init_values v
            SET payload=v.payload || jsonb_build_object(
                'verification',c.verification,'automatic',c.automatic,'proof',c.proof,'checked_at',c.checked_at,
                '_recheckAfter',greatest((v.payload->>'_recheckAfter')::timestamptz,
                    (v.payload->>'checked_at')::timestamptz, incoming.checked_at))
            FROM public.news_channels c
            LEFT JOIN jsonb_populate_recordset(NULL::public.news_channels, @channels) incoming ON incoming.id=c.id
            WHERE v.table_name='news_channels' AND v.row_key=jsonb_build_array(c.id)::text
                AND jsonb_build_array(c.publisher)::text=ANY(@keys)
            """, connection);
        command.Parameters.AddWithValue("channels", NpgsqlDbType.Jsonb,
            channels.ValueKind == JsonValueKind.Array ? channels.GetRawText() : "[]");
        command.Parameters.AddWithValue("keys", keys.ToArray());
        await command.ExecuteNonQueryAsync(token);
    }
}
