using System.Linq.Expressions;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Simulator.Persistence.Database;
using Simulator.Persistence.Entities;

namespace Simulator.Persistence.Seeding;

internal static class SeedReader
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    internal static Task<Dictionary<string, JsonObject>> PreviousAsync(ResearchDb db, string name, string[] keys,
        CancellationToken token) =>
        db.InitValues.AsNoTracking().Where(v => v.TableName == name && keys.Contains(v.RowKey))
            .ToDictionaryAsync(v => v.RowKey, v => JsonNode.Parse(v.Payload)!.AsObject(), token);

    internal static Task<Dictionary<string, JsonObject>> CurrentAsync(ResearchDb db, SeedTable table,
        JsonObject[] inputs, CancellationToken token)
    {
        switch (table.Name)
        {
            case "instruments":
                return CompositeAsync(db.Instruments, table, inputs, row =>
                {
                    var exchange = row["exchange"]!.GetValue<string>();
                    var market = row["market"]!.GetValue<string>();
                    var symbol = row["symbol"]!.GetValue<string>();
                    return i => i.Exchange == exchange && i.Market == market && i.Symbol == symbol;
                }, token);
            case "project_sources":
                return CompositeAsync(db.ProjectSources, table, inputs, row =>
                {
                    var symbol = row["symbol"]!.GetValue<string>();
                    var url = row["url"]!.GetValue<string>();
                    return s => s.Symbol == symbol && s.Url == url;
                }, token);
            case "coins":
                var coins = inputs.Select(r => r["id"]!.GetValue<long>()).ToArray();
                return ReadAsync(db.Coins.Where(c => coins.Contains(c.Id)), table, token);
            case "news_publishers":
                var publishers = inputs.Select(r => r["id"]!.GetValue<string>()).ToArray();
                return ReadAsync(db.NewsPublishers.Where(p => publishers.Contains(p.Id)), table, token);
            case "news_channels":
                var channels = inputs.Select(r => r["id"]!.GetValue<string>()).ToArray();
                return ReadAsync(db.NewsChannels.Where(c => channels.Contains(c.Id)), table, token);
            case "news_directory":
                var keys = inputs.Select(r => r["singleton"]!.GetValue<bool>()).ToArray();
                return ReadAsync(db.NewsDirectory.Where(d => keys.Contains(d.Singleton)), table, token);
            default:
                throw new InvalidDataException("Unknown seed table");
        }
    }

    // Ограничиваем число параметров на команду для больших пакетов составных ключей.
    private static async Task<Dictionary<string, JsonObject>> CompositeAsync<T>(IQueryable<T> query,
        SeedTable table, JsonObject[] inputs, Func<JsonObject, Expression<Func<T, bool>>> match,
        CancellationToken token) where T : class
    {
        var result = new Dictionary<string, JsonObject>();
        foreach (var batch in inputs.Chunk(512))
        {
            var rows = await ReadAsync(query.Where(AnyKey(batch, match)), table, token);
            foreach (var (key, value) in rows)
            {
                result.Add(key, value);
            }
        }
        return result;
    }

    // Составные ключи сравниваются целиком. Сбалансированное дерево ограничивает глубину выражения.
    private static Expression<Func<T, bool>> AnyKey<T>(JsonObject[] rows, Func<JsonObject, Expression<Func<T, bool>>> match)
    {
        var item = Expression.Parameter(typeof(T));
        Expression Combine(int start, int count) => count == 1
            ? Expression.Invoke(match(rows[start]), item)
            : Expression.OrElse(Combine(start, count / 2), Combine(start + count / 2, count - count / 2));
        return Expression.Lambda<Func<T, bool>>(Combine(0, rows.Length), item);
    }

    internal static Task<Dictionary<string, JsonObject>> PublisherChannelsAsync(ResearchDb db, SeedTable table,
        string[] ids, CancellationToken token) =>
        ReadAsync(db.NewsChannels.Where(c => ids.Contains(c.Publisher)), table, token);

    internal static Task<long?> GenerationAsync(ResearchDb db, CancellationToken token) =>
        db.NewsDirectory.Select(d => (long?)d.Generation).SingleOrDefaultAsync(token);

    internal static async Task<Dictionary<string, JsonObject>> CheckedChannelsAsync(ResearchDb db,
        Dictionary<string, JsonObject> prior, Dictionary<string, JsonObject> expected, CancellationToken token)
    {
        var table = SeedTable.Ordered.Single(t => t.Name == "news_channels");
        var revisions = prior.Values.Select(c => c["revision"]!.GetValue<Guid>()).ToArray();
        var history = await ReadAsync(db.NewsChannelHistory.Where(c => revisions.Contains(c.Revision)), table, token);
        var actual = await CurrentAsync(db, table, prior.Values.ToArray(), token);
        foreach (var (key, old) in prior)
        {
            token.ThrowIfCancellationRequested();
            if (!history.TryGetValue(key, out var archived) || !JsonNode.DeepEquals(old, archived) ||
                !actual.TryGetValue(key, out var current) || JsonNode.DeepEquals(old["revision"], current["revision"]))
            {
                throw new InvalidDataException("Unexpected channel archive or revision");
            }
            current.Remove("revision");
            if (!JsonNode.DeepEquals(current, expected[key]))
            {
                throw new InvalidDataException("Unexpected channel state after seed");
            }
        }
        return actual;
    }

    private static async Task<Dictionary<string, JsonObject>> ReadAsync<T>(IQueryable<T> query, SeedTable table,
        CancellationToken token) where T : class
    {
        var result = new Dictionary<string, JsonObject>();
        await foreach (var entity in query.AsNoTracking().AsAsyncEnumerable().WithCancellation(token))
        {
            var row = JsonSerializer.SerializeToNode(entity, Options)!.AsObject();
            if (entity is CoinRow coin)
            {
                row["network"] = JsonNode.Parse(coin.Network);
            }
            if (entity is NewsChannelRow or NewsChannelHistoryRow)
            {
                row.Remove("archived_at");
                row["parameters"] = JsonNode.Parse(row["parameters"]!.GetValue<string>());
                row["checked_at"] = row["checked_at"] is { } time ? SeedJson.Format(time.GetValue<DateTime>()) : null;
            }
            result.Add(SeedJson.Key(table, row), row);
        }
        return result;
    }
}
