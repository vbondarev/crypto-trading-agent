using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Simulator.Persistence.Database;

namespace Simulator.Persistence.Seeding;

internal sealed class SeedWriter(ResearchDb db, SeedTable table, JsonElement channels, bool allowInitialCoins)
{
    internal async Task<SeedCounts> ApplyAsync(JsonElement rows, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var inputs = rows.EnumerateArray().Select(row =>
        {
            token.ThrowIfCancellationRequested();
            return SeedJson.Incoming(table.Name, row);
        }).ToArray();
        if (inputs.Length == 0)
        {
            return new(0, 0, 0);
        }

        var current = await SeedReader.CurrentAsync(db, table, inputs, token);
        var keys = inputs.Select(row => SeedJson.Key(table, row)).ToArray();
        var previous = await SeedReader.PreviousAsync(db, table.Name, keys, token);
        var changes = new List<SeedChange>();
        foreach (var (row, key) in inputs.Zip(keys))
        {
            token.ThrowIfCancellationRequested();
            var change = SeedRules.Decide(table, row, current.GetValueOrDefault(key), previous.GetValueOrDefault(key),
                allowInitialCoins);
            if (change != null)
            {
                changes.Add(change);
            }
        }

        // UPDATE OF зависит от списка столбцов, а поколение справочника — от числа команд.
        var groups = changes.GroupBy(change => string.Join(',', change.Fields)).Select(g => g.ToArray()).ToArray();
        var delta = groups.Sum(g => SeedRules.GenerationDelta(table.Name, g[0].Fields, g.Length));
        // На первой загрузке строка поколения создаётся последней. До этого триггеры обновляют ноль строк.
        var before = groups.Length != 0 && table.Name is not ("instruments" or "news_directory")
            ? await SeedReader.GenerationAsync(db, token) : null;
        foreach (var group in groups)
        {
            await ApplyGroupAsync(group, current, token);
        }
        if (before.HasValue && await SeedReader.GenerationAsync(db, token) != checked(before.Value + delta))
        {
            throw new InvalidDataException("Unexpected directory generation after seed");
        }
        var inserted = changes.Count(c => c.Insert);
        return new(inserted, changes.Count - inserted, inputs.Length - changes.Count);
    }

    private async Task ApplyGroupAsync(SeedChange[] group, Dictionary<string, JsonObject> current, CancellationToken token)
    {
        var fields = group[0].Fields;
        var columns = string.Join(',', table.Columns);
        var assignments = string.Join(',', fields.Select(f => $"{f}=src.{f}"));
        var match = string.Join(" AND ", table.Keys.Select(k => $"dst.{k}=src.{k}"));
        var input = $"jsonb_populate_recordset(NULL::public.{table.Name}, @rows) AS src";
        var sql = group[0].Insert
            ? $"INSERT INTO public.{table.Name} ({columns}) SELECT {columns} FROM {input}"
            : $"UPDATE public.{table.Name} dst SET {assignments} FROM {input} WHERE {match}";
        var values = group.Select(c => c.Values).ToArray();
        var publisherReset = table.Name == "news_publishers" && SeedRules.ResetsPublisher(fields);
        var prior = new Dictionary<string, JsonObject>();
        var expected = new Dictionary<string, JsonObject>();
        if (publisherReset)
        {
            var ids = values.Select(v => v["id"]!.GetValue<string>()).ToArray();
            var channelTable = SeedTable.Ordered.Single(t => t.Name == "news_channels");
            prior = await SeedReader.PublisherChannelsAsync(db, channelTable, ids, token);
            foreach (var (key, row) in prior)
            {
                expected.Add(key, SeedRules.PredictChannel(row, null));
            }
        }
        else if (table.Name == "news_channels" && !group[0].Insert)
        {
            foreach (var change in group)
            {
                prior.Add(change.Key, current[change.Key]);
                expected.Add(change.Key, SeedRules.PredictChannel(current[change.Key], change));
            }
        }

        await WriteAsync(sql, values, token);
        var actual = prior.Count == 0 ? null : await SeedReader.CheckedChannelsAsync(db, prior, expected, token);
        var payloads = group.ToDictionary(c => c.Key, c => c.Payload);
        if (!publisherReset && actual != null && SeedRules.ResetsChannel(fields))
        {
            foreach (var change in group)
            {
                payloads[change.Key] = SeedRules.AfterReset(change.Payload, actual[change.Key],
                    change.Values["checked_at"]?.GetValue<string>(), publisher: false);
            }
        }
        await RecordAsync(table.Name, payloads, token);
        if (publisherReset && actual != null)
        {
            await RecordPublisherResetAsync(actual, token);
        }
    }

    // Триггер сбрасывает допуск даже при поставке без файла каналов.
    private async Task RecordPublisherResetAsync(Dictionary<string, JsonObject> actual, CancellationToken token)
    {
        var previous = await SeedReader.PreviousAsync(db, "news_channels", actual.Keys.ToArray(), token);
        if (previous.Count == 0)
        {
            return;
        }
        var incoming = channels.ValueKind == JsonValueKind.Array
            ? channels.EnumerateArray().ToDictionary(c => c.GetProperty("id").GetString()!, c => c.GetProperty("checked_at").GetString())
            : [];
        var payloads = previous.ToDictionary(p => p.Key, p =>
        {
            var channel = actual[p.Key];
            var time = incoming.GetValueOrDefault(channel["id"]!.GetValue<string>());
            return SeedRules.AfterReset(p.Value, channel, time, publisher: true);
        });
        await RecordAsync("news_channels", payloads, token);
    }

    private Task RecordAsync(string name, Dictionary<string, JsonObject> payloads, CancellationToken token) =>
        WriteAsync("""
            INSERT INTO public.init_values(table_name,row_key,payload)
            SELECT table_name,row_key,payload FROM jsonb_populate_recordset(NULL::public.init_values, @rows)
            ON CONFLICT(table_name,row_key) DO UPDATE SET payload=EXCLUDED.payload
            """, payloads.Select(p => new { table_name = name, row_key = p.Key, payload = p.Value }).ToArray(), token);

    private async Task WriteAsync<T>(string sql, T[] rows, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var parameter = new NpgsqlParameter("rows", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(rows) };
        if (await db.Database.ExecuteSqlRawAsync(sql, [parameter], token) != rows.Length)
        {
            throw new InvalidDataException("Unexpected affected row count");
        }
    }
}
