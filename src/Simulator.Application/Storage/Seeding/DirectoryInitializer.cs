using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Simulator.Application.Storage.Database;

namespace Simulator.Application.Storage.Seeding;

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
            var ready = await CheckAsync(connection, "SELECT EXISTS(SELECT FROM init_state WHERE id=1 AND ready)", token);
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
                var resolved = stage == "coins" ? await ResolveCoinInstrumentsAsync(connection, rows, token) : rows;
                totals.Add(stage, await new SeedWriter(connection, table, channels, !ready).ApplyAsync(resolved, token));
            }

            stage = "references";
            await db.Database.ExecuteSqlRawAsync("SET CONSTRAINTS ALL IMMEDIATE", token);
            if (!await CheckAsync(connection, """
                SELECT count(*)=2 FROM instruments WHERE exchange='Bybit' AND market='linear'
                    AND symbol IN ('BTCUSDT','ETHUSDT')
                """, token))
            {
                throw new InvalidDataException("Missing journal anchors");
            }
            if (totals.TryGetValue("project_sources", out var links) && links.Inserted + links.Updated > 0)
            {
                var (_, input) = inputs.Single(pair => pair.Key.Name == "project_sources");
                await using var verify = new NpgsqlCommand("""
                    SELECT NOT EXISTS (
                        SELECT FROM jsonb_populate_recordset(NULL::public.project_sources, @rows) src
                        JOIN public.news_channels c ON c.id=src.channel_id
                        WHERE c.url<>src.url OR c.format<>src.format OR lower(src.host)<>lower(split_part(c.url,'/',3))
                            OR NOT (
                                EXISTS (SELECT FROM coins b JOIN instruments i ON i.id=b.instrument_id
                                    WHERE src.asset='coin:' || b.id AND i.symbol=src.symbol
                                        AND i.exchange='Bybit' AND i.market='linear')
                            )
                    )
                    """, connection);
                verify.Parameters.AddWithValue("rows", NpgsqlTypes.NpgsqlDbType.Jsonb, input.GetRawText());
                if (await verify.ExecuteScalarAsync(token) is not true)
                {
                    throw new InvalidDataException("Invalid channel or market link");
                }
            }
            if (!await CheckAsync(connection, """
                SELECT NOT EXISTS (
                    SELECT FROM project_sources s
                    WHERE s.asset LIKE 'coin:%' AND s.status='verified'
                        AND NOT EXISTS (
                            SELECT FROM coins b JOIN instruments i ON i.id=b.instrument_id
                            WHERE s.asset='coin:' || b.id AND i.symbol=s.symbol
                                AND i.exchange='Bybit' AND i.market='linear'))
                """, token))
            {
                throw new InvalidDataException("Unmapped project source");
            }
            if (!ready)
            {
                await using var missing = new NpgsqlCommand("""
                    SELECT EXISTS (SELECT (item->>'id')::bigint FROM jsonb_array_elements(@rows) item
                                   EXCEPT SELECT id FROM public.coins)
                    """, connection);
                missing.Parameters.AddWithValue("rows", NpgsqlTypes.NpgsqlDbType.Jsonb,
                    inputs.Single(pair => pair.Key.Name == "coins").Value.GetRawText());
                if (await missing.ExecuteScalarAsync(token) is not false || !await CheckAsync(connection, """
                    SELECT (SELECT count(*)>=29 FROM news_publishers WHERE selected)
                       AND (SELECT count(*)>=35 FROM news_channels c JOIN news_publishers p ON c.publisher=p.id WHERE p.selected)
                       AND (SELECT count(*)>=6 FROM project_sources)
                       AND EXISTS(SELECT FROM news_directory WHERE singleton)
                    """, token))
                {
                    throw new InvalidDataException("Incomplete initial catalog");
                }
                await db.Database.ExecuteSqlRawAsync("INSERT INTO init_state(id,ready) VALUES (1,true)", token);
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

    private static async Task<JsonElement> ResolveCoinInstrumentsAsync(
        NpgsqlConnection connection, JsonElement rows, CancellationToken token)
    {
        await using var command = new NpgsqlCommand("""
            SELECT CASE WHEN bool_or(item->'instrument'<>'null'::jsonb AND i.id IS NULL)
                    OR count(i.id) <> count(DISTINCT i.id) THEN NULL
                ELSE coalesce(jsonb_agg((item-'instrument') || jsonb_build_object('instrument_id',i.id)), '[]')::text END
            FROM jsonb_array_elements(@rows) item
            LEFT JOIN public.instruments i ON (i.exchange,i.market,i.symbol)=(
                item->'instrument'->>'exchange',item->'instrument'->>'market',item->'instrument'->>'symbol')
            """, connection);
        command.Parameters.AddWithValue("rows", NpgsqlTypes.NpgsqlDbType.Jsonb, rows.GetRawText());
        if (await command.ExecuteScalarAsync(token) is not string result)
        {
            throw new InvalidDataException("Unknown or duplicate coin instrument");
        }
        using var document = JsonDocument.Parse(result);
        return document.RootElement.Clone();
    }

    private static async Task<bool> CheckAsync(NpgsqlConnection connection, string sql, CancellationToken token)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(token) is true;
    }
}
