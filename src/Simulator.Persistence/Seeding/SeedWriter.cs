using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Simulator.Persistence.Database;
using Simulator.Persistence.Entities;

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

        // Состав SET определяет сброс допуска, группировка влияет на поколение справочника.
        var groups = changes.GroupBy(change => string.Join(',', change.Fields)).Select(g => g.ToArray()).ToArray();
        var delta = groups.Sum(g => SeedRules.GenerationDelta(table.Name, g[0].Fields, g.Length));
        // На первой загрузке строка поколения создаётся последней. До этого увеличивать нечего.
        var before = groups.Length != 0 && table.Name is not ("instruments" or "news_directory")
            ? await SeedReader.GenerationAsync(db, token) : null;
        foreach (var group in groups)
        {
            await ApplyGroupAsync(group, current, previous, token);
        }
        if (before.HasValue)
        {
            var expected = checked(before.Value + delta);
            if (delta != 0 && await db.NewsDirectory.Where(d => d.Generation == before.Value)
                .ExecuteUpdateAsync(set => set.SetProperty(d => d.Generation, d => d.Generation + delta), token) != 1 ||
                await SeedReader.GenerationAsync(db, token) != expected)
            {
                throw new InvalidDataException("Unexpected directory generation after seed");
            }
        }
        var inserted = changes.Count(c => c.Insert);
        return new(inserted, changes.Count - inserted, inputs.Length - changes.Count);
    }

    private async Task ApplyGroupAsync(SeedChange[] group, Dictionary<string, JsonObject> current,
        Dictionary<string, JsonObject> previous, CancellationToken token)
    {
        var fields = group[0].Fields;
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

        if (prior.Count != 0)
        {
            // EF AddRange формирует INSERT для каждой строки. Копируем точные значения OLD
            // одним INSERT SELECT по ревизиям, включая время архивирования на сервере.
            var revisions = prior.Values.Select(c => c["revision"]!.GetValue<Guid>()).ToArray();
            if (await db.Database.ExecuteSqlAsync($"""
                INSERT INTO news_channel_history SELECT c.*, clock_timestamp()
                FROM news_channels c WHERE c.revision = ANY({revisions})
                """, token) != prior.Count)
            {
                throw new InvalidDataException("Unexpected channel archive count");
            }
        }

        if (table.Name == "news_channels" && !group[0].Insert)
        {
            // Включаем рассчитанные поля в ту же команду, не меняя эталон поставки.
            fields = SeedRules.ChannelAssignments(fields);
            values = group.Select(change => expected[change.Key]).ToArray();
        }
        await WriteGroupAsync(values, fields, token);
        if (publisherReset && prior.Count != 0)
        {
            await ResetPublisherChannelsAsync(prior, token);
        }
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
        await RecordAsync(table.Name, payloads, previous, token);
        if (publisherReset && actual != null)
        {
            await RecordPublisherResetAsync(actual, token);
        }
    }

    private async Task ResetPublisherChannelsAsync(Dictionary<string, JsonObject> prior, CancellationToken token)
    {
        var revisions = prior.Values.Select(c => c["revision"]!.GetValue<Guid>()).ToArray();
        var affected = await db.NewsChannels.Where(c => revisions.Contains(c.Revision))
            .ExecuteUpdateAsync(set => set
                .SetProperty(c => c.Revision, c => Guid.NewGuid())
                .SetProperty(c => c.Verification, "pending")
                .SetProperty(c => c.CheckedAt, (DateTime?)null)
                .SetProperty(c => c.Proof, (string?)null)
                .SetProperty(c => c.Automatic, false), token);
        if (affected != revisions.Length)
        {
            throw new InvalidDataException("Unexpected publisher channel count");
        }
    }

    // Сброс касается каналов даже при поставке одного файла издателей.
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
        await RecordAsync("news_channels", payloads, previous, token);
    }

    private async Task WriteGroupAsync(JsonObject[] rows, string[] fields, CancellationToken token)
    {
        switch (table.Name)
        {
            case "instruments":
                Stage(db.Instruments, rows.Select(r => r.Deserialize<InstrumentRow>(Options)!), fields);
                break;
            case "coins":
                Stage(db.Coins, rows.Select(r => ConvertRow<CoinRow>(r, "network")), fields);
                break;
            case "news_publishers":
                Stage(db.NewsPublishers, rows.Select(r => r.Deserialize<NewsPublisherRow>(Options)!), fields);
                break;
            case "project_sources":
                Stage(db.ProjectSources, rows.Select(r => r.Deserialize<ProjectSourceRow>(Options)!), fields);
                break;
            case "news_directory":
                db.NewsDirectory.AddRange(rows.Select(r => new NewsDirectoryRow { Singleton = r["singleton"]!.GetValue<bool>() }));
                break;
            case "news_channels":
                var channels = rows.Select(r => ConvertRow<NewsChannelRow>(r, "parameters")).ToArray();
                if (fields.Length != 0)
                {
                    await UpdateChannelsAsync(channels, fields, token);
                    return;
                }
                await InsertChannelsAsync(channels, token);
                return;
            default: throw new InvalidDataException("Unknown seed table");
        }
        await SaveAsync(db, rows.Length, token);
    }

    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private static T ConvertRow<T>(JsonObject source, string jsonField) where T : class
    {
        var row = source.DeepClone().AsObject();
        row[jsonField] = source[jsonField]!.ToJsonString();
        if (row["revision"] == null)
        {
            row.Remove("revision");
        }
        if (row["checked_at"] is { } time)
        {
            row["checked_at"] = SeedJson.Time(time.GetValue<string>());
        }
        var entity = row.Deserialize<T>(Options)!;
        // DateTime.MinValue означает -infinity для Npgsql. Один тик отбрасывается
        // при переводе в микросекунды и сохраняет конечную дату 0001-01-01.
        if (entity is NewsChannelRow channel && channel.CheckedAt == DateTime.MinValue)
        {
            channel.CheckedAt = DateTime.SpecifyKind(DateTime.MinValue.AddTicks(1), DateTimeKind.Utc);
        }
        return entity;
    }

    private static void Stage<T>(DbSet<T> set, IEnumerable<T> rows, string[] fields) where T : class
    {
        if (fields.Length == 0)
        {
            set.AddRange(rows);
            return;
        }
        var properties = set.EntityType.GetProperties().Where(p => fields.Contains(p.GetColumnName())).ToArray();
        if (properties.Length != fields.Length)
        {
            throw new InvalidDataException("Unexpected seed assignment");
        }
        foreach (var row in rows)
        {
            var entry = set.Attach(row);
            foreach (var property in properties)
            {
                entry.Property(property.Name).IsModified = true;
            }
        }
    }

    private async Task InsertChannelsAsync(NewsChannelRow[] rows, CancellationToken token)
    {
        // При повторе альтернативного ключа проверку должна выполнить БД с исходным
        // SQLSTATE 23505. EF не может отслеживать обе строки одновременно.
        var keys = new HashSet<(string Publisher, string Url, string Topic)>();
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            var key = (row.Publisher, row.Url, row.Topic);
            if (!keys.Add(key))
            {
                await SaveAsync(db, keys.Count, token);
                keys.Clear();
                keys.Add(key);
            }
            db.NewsChannels.Add(row);
        }
        await SaveAsync(db, keys.Count, token);
    }

    // EF не меняет альтернативный ключ отслеживаемой сущности. Параллельные массивы
    // значений связываются по ID через array_position в одном UPDATE для всей группы.
    private async Task UpdateChannelsAsync(NewsChannelRow[] rows, string[] fields, CancellationToken token)
    {
        var ids = rows.Select(c => c.Id).ToArray();
        var affected = await db.NewsChannels.Where(c => ids.Contains(c.Id)).ExecuteUpdateAsync(set =>
        {
            set.SetProperty(c => c.Revision, c => Guid.NewGuid());
            if (fields.Contains("publisher"))
            {
                var values = rows.Select(c => c.Publisher).ToArray();
                set.SetProperty(c => c.Publisher, c => values[Array.IndexOf(ids, c.Id)]);
            }
            if (fields.Contains("url"))
            {
                var values = rows.Select(c => c.Url).ToArray();
                set.SetProperty(c => c.Url, c => values[Array.IndexOf(ids, c.Id)]);
            }
            if (fields.Contains("topic"))
            {
                var values = rows.Select(c => c.Topic).ToArray();
                set.SetProperty(c => c.Topic, c => values[Array.IndexOf(ids, c.Id)]);
            }
            if (fields.Contains("format"))
            {
                var values = rows.Select(c => c.Format).ToArray();
                set.SetProperty(c => c.Format, c => values[Array.IndexOf(ids, c.Id)]);
            }
            if (fields.Contains("enabled"))
            {
                var values = rows.Select(c => c.Enabled).ToArray();
                set.SetProperty(c => c.Enabled, c => values[Array.IndexOf(ids, c.Id)]);
            }
            if (fields.Contains("parameters"))
            {
                // JsonElement[] передаётся как jsonb[], тогда как string[] даёт text[].
                var values = rows.Select(c => JsonSerializer.Deserialize<JsonElement>(c.Parameters)).ToArray();
                set.SetProperty(c => (object)c.Parameters, c => (object)values[Array.IndexOf(ids, c.Id)]);
            }
            if (fields.Contains("verification"))
            {
                var values = rows.Select(c => c.Verification).ToArray();
                set.SetProperty(c => c.Verification, c => values[Array.IndexOf(ids, c.Id)]);
            }
            if (fields.Contains("automatic"))
            {
                var values = rows.Select(c => c.Automatic).ToArray();
                set.SetProperty(c => c.Automatic, c => values[Array.IndexOf(ids, c.Id)]);
            }
            if (fields.Contains("checked_at"))
            {
                var values = rows.Select(c => c.CheckedAt).ToArray();
                set.SetProperty(c => c.CheckedAt, c => values[Array.IndexOf(ids, c.Id)]);
            }
            if (fields.Contains("proof"))
            {
                var values = rows.Select(c => c.Proof).ToArray();
                set.SetProperty(c => c.Proof, c => values[Array.IndexOf(ids, c.Id)]);
            }
            if (fields.Contains("limitations"))
            {
                var values = rows.Select(c => c.Limitations).ToArray();
                set.SetProperty(c => c.Limitations, c => values[Array.IndexOf(ids, c.Id)]);
            }
        }, token);
        if (affected != rows.Length)
        {
            throw new InvalidDataException("Unexpected channel count");
        }
    }

    // Таблица заблокирована до завершения init. Обновляются только ранее прочитанные ключи.
    private async Task RecordAsync(string name, Dictionary<string, JsonObject> payloads,
        Dictionary<string, JsonObject> previous, CancellationToken token)
    {
        var updates = payloads.Keys.Where(previous.ContainsKey).ToArray();
        if (updates.Length != 0)
        {
            var values = updates.Select(key => payloads[key].Deserialize<JsonElement>()).ToArray();
            var affected = await db.InitValues.Where(v => v.TableName == name && updates.Contains(v.RowKey))
                .ExecuteUpdateAsync(set => set.SetProperty(v => (object)v.Payload,
                    v => (object)values[Array.IndexOf(updates, v.RowKey)]), token);
            if (affected != updates.Length)
            {
                throw new InvalidDataException("Unexpected seed baseline count");
            }
        }
        if (payloads.Count > updates.Length)
        {
            db.InitValues.AddRange(payloads.Where(p => !previous.ContainsKey(p.Key)).Select(p =>
                new InitValueRow { TableName = name, RowKey = p.Key, Payload = p.Value.ToJsonString() }));
            await SaveAsync(db, payloads.Count - updates.Length, token);
        }
    }

    internal static async Task SaveAsync(ResearchDb db, int count, CancellationToken token)
    {
        try
        {
            if (await db.SaveChangesAsync(token) != count)
            {
                throw new InvalidDataException("Unexpected affected row count");
            }
            db.ChangeTracker.Clear();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException pg)
        {
            ExceptionDispatchInfo.Throw(pg);
        }
    }
}
