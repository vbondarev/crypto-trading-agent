using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Simulator.Application.Storage;

internal sealed class SeedWriter(NpgsqlConnection connection, SeedTable table)
{
    private string Key => $"jsonb_build_array({string.Join(',', table.Keys.Select(key => "src." + key))})::text";
    private string Match => string.Join(" AND ", table.Keys.Select(key => $"dst.{key}=src.{key}"));
    private string Input => $"jsonb_populate_recordset(NULL::public.{table.Name}, @rows) AS src";

    internal async Task<SeedCounts> ApplyAsync(JsonElement rows, CancellationToken token)
    {
        // Сравниваем уже приведённые к типам PostgreSQL значения (в том числе время и jsonb).
        // Только поля, не изменённые локально после предыдущей поставки, разрешено обновлять.
        var data = rows.GetRawText();
        var changes = new Dictionary<string, List<string>>();
        var fields = table.Fields.Keys.Except(table.Keys).ToArray();
        await using (var read = new NpgsqlCommand($"""
            SELECT {Key}, dst.{table.Keys[0]} IS NULL,
                   ARRAY(SELECT f FROM unnest(@fields) f
                         WHERE to_jsonb(dst)->f = previous.payload->f
                           AND to_jsonb(src)->f IS DISTINCT FROM previous.payload->f)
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
            await using var command = new NpgsqlCommand($"""
                {operation};
                INSERT INTO public.init_values(table_name,row_key,payload)
                SELECT @name,{Key},to_jsonb(src) FROM {Input} WHERE {Key}=ANY(@keys)
                ON CONFLICT(table_name,row_key) DO UPDATE SET payload={applied};
                """, connection);
            command.Parameters.AddWithValue("rows", NpgsqlDbType.Jsonb, data);
            command.Parameters.AddWithValue("name", table.Name);
            command.Parameters.AddWithValue("keys", keys.ToArray());
            if (action.Length != 0)
            {
                command.Parameters.AddWithValue("ignored", table.Fields.Keys.Except(changed).ToArray());
            }
            if (await command.ExecuteNonQueryAsync(token) != 2 * keys.Count)
            {
                throw new InvalidDataException("Unexpected affected row count");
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
}
