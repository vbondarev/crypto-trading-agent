using System.Runtime.ExceptionServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Npgsql;
using Simulator.Persistence.Database;

namespace Simulator.Persistence.Seeding;

internal static class DirectoryInitializer
{
    internal static Dictionary<string, string> DefaultFiles(string? directory = null) =>
        SeedTable.Ordered.ToDictionary(t => t.Name,
            t => Path.Combine(directory ?? Path.Combine(AppContext.BaseDirectory, "Seed"), t.Name + ".json"));

    internal static async Task<IReadOnlyDictionary<string, SeedCounts>> InitializeAsync(
        ResearchDb db, IReadOnlyDictionary<string, string> files, ILogger logger, CancellationToken token)
    {
        var id = Guid.NewGuid();
        var stage = "registry";
        logger.LogInformation("Init {OperationId} started, {Tables} tables", id, files.Count);
        try
        {
            if (files.Count == 0 || files.Keys.Except(SeedTable.Ordered.Select(t => t.Name)).Any())
            {
                throw new InvalidDataException("Unknown or missing seed table");
            }
            var inputs = new Dictionary<SeedTable, JsonElement>();
            foreach (var table in SeedTable.Ordered)
            {
                if (files.TryGetValue(table.Name, out var path))
                {
                    stage = table.Name;
                    inputs.Add(table, await table.ReadAsync(path, token));
                }
            }

            stage = "schema";
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(219,1)", token);
            await DatabaseAccess.CheckHistoryAsync(db, token);
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            await db.Database.ExecuteSqlRawAsync("""
                SET LOCAL TIME ZONE 'UTC';
                LOCK TABLE coins, instruments, news_publishers, news_channels, project_sources,
                    news_directory, init_values, init_state IN SHARE ROW EXCLUSIVE MODE;
                SELECT pg_advisory_xact_lock(231,1)
                """, token);
            var ready = await DatabaseAccess.DirectoryReadyAsync(db, token);
            if (!ready)
            {
                foreach (var required in SeedTable.Ordered)
                {
                    stage = required.Name;
                    if (!inputs.TryGetValue(required, out var rows) || rows.GetArrayLength() == 0)
                    {
                        throw new InvalidDataException("Missing initial data");
                    }
                }
            }

            logger.LogInformation("Init {OperationId} schema verified, first run {FirstRun}", id, !ready);
            var totals = new Dictionary<string, SeedCounts>();
            var channels = inputs.FirstOrDefault(pair => pair.Key.Name == "news_channels").Value;
            foreach (var (table, rows) in inputs)
            {
                stage = table.Name;
                if (!ready && stage == "coins" && rows.GetArrayLength() != 100)
                {
                    throw new InvalidDataException("Expected 100 coins");
                }
                if (!ready && stage == "coins" && rows.EnumerateArray().Any(row => row.GetProperty("id").GetInt64() > 100))
                {
                    throw new InvalidDataException("Initial coin IDs must be exactly 1 through 100");
                }
                var resolved = stage == "coins" ? await SeedCoins.ResolveAsync(db, rows, token) : rows;
                totals.Add(stage, await new SeedWriter(connection, table, channels, !ready).ApplyAsync(resolved, token));
            }

            stage = "references";
            await db.Database.ExecuteSqlRawAsync("SET CONSTRAINTS ALL IMMEDIATE", token);
            if (await db.Instruments.CountAsync(i => i.Exchange == "Bybit" && i.Market == "linear" &&
                (i.Symbol == "BTCUSDT" || i.Symbol == "ETHUSDT"), token) != 2)
            {
                throw new InvalidDataException("Missing journal anchors");
            }
            if (totals.TryGetValue("project_sources", out var links) && links.Inserted + links.Updated > 0)
            {
                var (_, input) = inputs.Single(pair => pair.Key.Name == "project_sources");
                await VerifySourcesAsync(db, input, token);
            }
            var bindings = db.Coins
                .Join(db.Instruments.Where(i => i.Exchange == "Bybit" && i.Market == "linear"),
                    c => c.InstrumentId, i => i.Id, (c, i) => new { c.Id, i.Symbol });
            if (await db.ProjectSources.AnyAsync(source =>
                source.Status == "verified" && source.Asset.StartsWith("coin:") &&
                !bindings.Any(b => b.Symbol == source.Symbol && source.Asset == "coin:" + b.Id.ToString()), token))
            {
                throw new InvalidDataException("Unmapped project source");
            }
            if (!ready)
            {
                var coinIds = inputs.Single(pair => pair.Key.Name == "coins").Value.EnumerateArray()
                    .Select(row => row.GetProperty("id").GetInt64()).Distinct().ToArray();
                var selected = db.NewsPublishers.Where(p => p.Selected);
                var channelsOfSelected = db.NewsChannels.Join(selected, c => c.Publisher, p => p.Id, (c, _) => c);
                // Сохраняем Count внутри SQL-подзапроса при построении выражения EF.
                var projects = db.ProjectSources.AsQueryable();
                if (await db.Coins.CountAsync(c => coinIds.Contains(c.Id), token) != coinIds.Length ||
                    !await db.NewsDirectory.AnyAsync(d => d.Singleton && selected.Count() >= 29 &&
                        channelsOfSelected.Count() >= 35 && projects.Count() >= 6, token))
                {
                    throw new InvalidDataException("Incomplete initial catalog");
                }
                await MarkReadyAsync(transaction.GetDbTransaction(), token);
            }
            stage = "commit";
            await transaction.CommitAsync(token);
            foreach (var (table, count) in totals)
            {
                logger.LogInformation("Init {OperationId} {Table} inserted {Inserted}, updated {Updated}, unchanged {Unchanged}",
                    id, table, count.Inserted, count.Updated, count.Unchanged);
            }
            logger.LogInformation("Init {OperationId} committed", id);
            return totals;
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("Init {OperationId} cancelled at {Stage}", id, stage);
            throw;
        }
        catch (Exception ex)
        {
            var reason = ex switch
            {
                InvalidDataException => ex.Message,
                PostgresException pg => pg.SqlState,
                _ => ex.GetType().Name,
            };
            logger.LogError("Init {OperationId} failed at {Stage} ({Reason})", id, stage, reason);
            throw;
        }
    }

    private static async Task VerifySourcesAsync(ResearchDb db, JsonElement rows, CancellationToken token)
    {
        var ids = new HashSet<string>();
        var symbols = new HashSet<string>();
        foreach (var row in rows.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            ids.Add(row.GetProperty("channel_id").GetString()!);
            symbols.Add(row.GetProperty("symbol").GetString()!);
        }
        var channels = await db.NewsChannels.Where(c => ids.Contains(c.Id))
            .Select(c => new { c.Id, c.Url, c.Format })
            .ToDictionaryAsync(c => c.Id, token);
        var assets = await db.Coins
            .Join(db.Instruments.Where(i => i.Exchange == "Bybit" && i.Market == "linear" && symbols.Contains(i.Symbol)),
                c => c.InstrumentId, i => i.Id, (c, i) => new { i.Symbol, c.Id })
            .ToDictionaryAsync(x => x.Symbol, x => ProjectLink.Asset(x.Id), token);

        foreach (var row in rows.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            // Как и прежнее внутреннее соединение, проверяем только строки с найденным каналом.
            if (!channels.TryGetValue(row.GetProperty("channel_id").GetString()!, out var channel))
            {
                continue;
            }
            if (channel.Url != row.GetProperty("url").GetString() ||
                channel.Format != row.GetProperty("format").GetString() ||
                !ProjectLink.MatchesHost(row.GetProperty("host").GetString()!, channel.Url) ||
                !assets.TryGetValue(row.GetProperty("symbol").GetString()!, out var asset) ||
                asset != row.GetProperty("asset").GetString())
            {
                throw new InvalidDataException("Invalid channel or market link");
            }
        }
    }

    private static async Task MarkReadyAsync(System.Data.Common.DbTransaction transaction, CancellationToken token)
    {
        // Отдельное отслеживание не затрагивает изменения вызывающего кода. Соединение и транзакция остаются у мигратора.
        await using var db = new ResearchDb();
        db.Database.SetDbConnection(transaction.Connection!);
        await using var enlisted = await db.Database.UseTransactionAsync(transaction, token);
        db.InitState.Add(new() { Id = 1, Ready = true });
        try
        {
            await db.SaveChangesAsync(token);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException error)
        {
            // Сохраняем исходную ошибку и SQLSTATE для мигратора и журнала.
            ExceptionDispatchInfo.Throw(error);
        }
    }
}
