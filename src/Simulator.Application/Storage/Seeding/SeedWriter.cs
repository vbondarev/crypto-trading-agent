using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Simulator.Application.Storage.Seeding;

internal sealed class SeedWriter(NpgsqlConnection connection, SeedTable table, JsonElement channels, bool allowInitialCoins)
{
    private string Key => $"jsonb_build_array({string.Join(',', table.Keys.Select(key => "src." + key))})::text";
    private string Match => string.Join(" AND ", table.Keys.Select(key => $"dst.{key}=src.{key}"));
    private string Input => $"jsonb_populate_recordset(NULL::public.{table.Name}, @rows) AS src";

    private IEnumerable<string> Columns => table.Fields.Keys.Select(column => column == "instrument" ? "instrument_id" : column);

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
        var fields = Columns.Except(table.Keys).ToArray();
        var conflict = table.Name == "coins" ? """
                dst.id IS NOT NULL AND (
                    (dst.instrument_id IS NOT NULL AND src.instrument_id IS NOT NULL AND dst.instrument_id<>src.instrument_id)
                    OR EXISTS (SELECT FROM jsonb_each(src.network) n WHERE
                        (dst.network ? n.key AND dst.network->n.key<>n.value)
                        OR (previous.payload->'network' ? n.key AND previous.payload->'network'->n.key<>n.value))
                    OR (dst.symbol<>src.symbol AND src.symbol IS DISTINCT FROM previous.payload->>'symbol'))
                """ : table.Name == "project_sources" ? """
                dst.asset IS NOT NULL AND dst.asset<>src.asset
                """ : "false";
        var change = table.Name == "coins" ? """
            CASE WHEN f='network' THEN EXISTS (SELECT FROM jsonb_each(src.network) n
                WHERE NOT dst.network ? n.key AND NOT coalesce(previous.payload->'network','{}') ? n.key)
            ELSE to_jsonb(dst)->f = previous.payload->f END
            """ : "to_jsonb(dst)->f = previous.payload->f";
        await using (var read = new NpgsqlCommand($"""
            SELECT {Key}, dst.{table.Keys[0]} IS NULL,
                   ARRAY(SELECT f FROM unnest(@fields) f
                         WHERE {change}
                           AND to_jsonb(src)->f IS DISTINCT FROM previous.payload->f
                           AND (@name<>'coins' OR to_jsonb(src)->f <> 'null'::jsonb)
                           AND {(table.Name == "news_channels" ? ChannelCheck : "true")}),
                   {conflict}, previous.row_key IS NOT NULL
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
                    throw new InvalidDataException("Directory identity conflict");
                }
                if (isNew && table.Name == "coins" && !allowInitialCoins)
                {
                    if (reader.GetBoolean(4))
                    {
                        // Запись ранее удалена вручную, её ID остаётся зарезервированным.
                        continue;
                    }

                    throw new InvalidDataException("New coin IDs are assigned by the catalog");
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
            var columns = string.Join(',', Columns);
            var changed = action.Split(',', StringSplitOptions.RemoveEmptyEntries);
            var additions = """
                (SELECT coalesce(jsonb_object_agg(n.key,n.value),'{}') FROM jsonb_each(src.network) n
                 WHERE NOT dst.network ? n.key AND NOT EXISTS (
                     SELECT FROM public.init_values v WHERE v.table_name='coins'
                       AND v.row_key=jsonb_build_array(src.id)::text AND v.payload->'network' ? n.key))
                """;
            var assignments = string.Join(',', changed.Select(field => field switch
            {
                "network" => $"network=dst.network||{additions}",
                _ => $"{field}=src.{field}",
            }));
            var operation = action.Length == 0
                ? $"INSERT INTO public.{table.Name} ({columns}) SELECT {columns} FROM {Input} WHERE {Key}=ANY(@keys)"
                : $"UPDATE public.{table.Name} dst SET {assignments} FROM {Input} WHERE {Match} AND {Key}=ANY(@keys)";
            // Если ручное отключение совпало с новым файлом, не присваивать его поставке.
            // Меняем эталон только тех полей, которые действительно записали.
            var applied = action.Length == 0
                ? "EXCLUDED.payload"
                : "init_values.payload || (EXCLUDED.payload - @ignored)";
            var payload = table.Name == "instruments" ? "(to_jsonb(src)-'id')" : "to_jsonb(src)";
            var input = Input;
            var join = "";
            var managed = changed.AsEnumerable();
            if (table.Name == "coins" && changed.Contains("network"))
            {
                // Даже при первой записи эталона сохраняем только обновлённые поля
                // и реально добавленные сети.
                operation = $"WITH updated AS ({operation} RETURNING dst.id, dst.network AS after)";
                input += " JOIN updated u ON u.id=src.id JOIN public.coins prior ON prior.id=src.id";
                payload = """
                    (to_jsonb(src) - @ignored) || jsonb_build_object('network',
                        (SELECT coalesce(jsonb_object_agg(n.key,n.value),'{}')
                         FROM jsonb_each(u.after) n WHERE NOT prior.network ? n.key))
                    """;
                applied += " || jsonb_build_object('network',coalesce(init_values.payload->'network','{}')||(EXCLUDED.payload->'network'))";
            }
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
                {operation}{(input == Input ? ";" : "")}
                INSERT INTO public.init_values(table_name,row_key,payload)
                SELECT @name,{Key},{payload} FROM {input} {join} WHERE {Key}=ANY(@keys)
                ON CONFLICT(table_name,row_key) DO UPDATE SET payload={applied};
                """, connection);
            command.Parameters.AddWithValue("rows", NpgsqlDbType.Jsonb, data);
            command.Parameters.AddWithValue("name", table.Name);
            command.Parameters.AddWithValue("keys", keys.ToArray());
            if (action.Length != 0)
            {
                command.Parameters.AddWithValue("ignored", Columns.Except(managed.Where(x => x != "network")).ToArray());
            }
            if (await command.ExecuteNonQueryAsync(token) != (input == Input ? 2 : 1) * keys.Count)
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
