using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;
using Simulator.Persistence.Database;
using Simulator.Persistence.Seeding;

namespace Simulator.Postgres.Tests;

public sealed class DirectoryInitializerTests : TestDatabase
{
    protected override bool InitializeDirectory => false;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Task<IReadOnlyDictionary<string, SeedCounts>> ApplyAsync(
        ResearchDb db, Dictionary<string, string>? files = null) =>
        Migrator.Program.InitializeAsync(db,
            (files ?? Fixture.Files()).Reverse().SelectMany(pair => new[] { pair.Key, pair.Value }).ToArray(),
            NullLogger.Instance, Token);

    private static async Task<JsonObject> ReadAsync(string path) =>
        JsonNode.Parse(await File.ReadAllTextAsync(path, Token))!.AsObject();

    private static Task<string> SnapshotAsync(ResearchDb db) =>
        db.Database.SqlQueryRaw<string>("""
            SELECT jsonb_build_array(
                (SELECT jsonb_agg(v ORDER BY v.table_name,v.row_key) FROM init_values v),
                (SELECT jsonb_agg(s) FROM init_state s),
                (SELECT jsonb_agg(d) FROM news_directory d),
                (SELECT jsonb_agg(c ORDER BY c.id) FROM news_channels c),
                (SELECT jsonb_agg(p ORDER BY p.id) FROM news_publishers p),
                (SELECT jsonb_agg(l ORDER BY l.symbol,l.url) FROM project_sources l),
                (SELECT jsonb_agg(b ORDER BY b.id) FROM coins b),
                (SELECT jsonb_agg(i ORDER BY i.id) FROM instruments i)
            )::text AS "Value"
            """).SingleAsync(Token);

    [Fact]
    public async Task ReadyFlagRollbackAndRetryLeaveUnrelatedChangesPending()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var options = new DbContextOptionsBuilder<ResearchDb>().UseNpgsql(OwnerConnection)
            .LogTo((id, _) => id == RelationalEventId.CommandExecuted, data =>
            {
                if (data is CommandExecutedEventData command &&
                    command.Command.CommandText.StartsWith("SELECT EXISTS", StringComparison.Ordinal) &&
                    command.Command.CommandText.Contains("FROM news_directory AS", StringComparison.Ordinal))
                {
                    cancel.Cancel();
                }
            }).Options;
        await using var db = new ResearchDb(options);
        var pending = db.Accounts.Add(new() { CodexOwnerKey = "pending", CreatedAt = DateTime.UtcNow });
        var empty = await SnapshotAsync(db);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            DirectoryInitializer.InitializeAsync(db, Fixture.Files(), NullLogger.Instance, cancel.Token));
        Assert.Equal(empty, await SnapshotAsync(db));
        Assert.Equal(EntityState.Added, pending.State);
        await ApplyAsync(db);
        Assert.True(await DatabaseAccess.DirectoryReadyAsync(db, Token));
        Assert.False(await db.Accounts.AnyAsync(Token));
        Assert.Equal(EntityState.Added, pending.State);
        Assert.Single(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task CoinKeysUseExchangeMarketAndSymbolAndRejectDuplicateBindings()
    {
        await using var db = new ResearchDb(OwnerConnection);
        var empty = await SnapshotAsync(db);
        var files = Fixture.Files();
        var coins = await ReadAsync(files["coins"]);
        foreach (var field in new[] { "market", "exchange", "symbol" })
        {
            var invalid = coins.DeepClone();
            invalid["rows"]![0]!["instrument"]![field] = "unknown";
            await File.WriteAllTextAsync(files["coins"], invalid.ToJsonString(), Token);
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => ApplyAsync(db));
            Assert.Equal("Unknown or duplicate coin instrument", error.Message);
            Assert.Equal(empty, await SnapshotAsync(db));
        }
        var duplicate = coins.DeepClone();
        duplicate["rows"]![3]!["instrument"] = coins["rows"]![0]!["instrument"]!.DeepClone();
        await File.WriteAllTextAsync(files["coins"], duplicate.ToJsonString(), Token);
        var failure = await Assert.ThrowsAsync<InvalidDataException>(() => ApplyAsync(db));
        Assert.Equal("Unknown or duplicate coin instrument", failure.Message);
        Assert.Equal(empty, await SnapshotAsync(db));

        await File.WriteAllTextAsync(files["coins"], coins.ToJsonString(), Token);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO instruments(exchange,market,symbol) VALUES ('Other','linear','BTCUSDT'),('Bybit','spot','BTCUSDT')
            """, Token);
        await ApplyAsync(db);
        var instrument = await db.Coins.Where(c => c.Id == 1).Select(c => c.InstrumentId).SingleAsync(Token);
        Assert.Equal(await db.Instruments.Where(i => i.Exchange == "Bybit" && i.Market == "linear" && i.Symbol == "BTCUSDT")
            .Select(i => i.Id).SingleAsync(Token), instrument);
        Assert.Null(await db.Coins.Where(c => c.Id == 4).Select(c => c.InstrumentId).SingleAsync(Token));
        coins["rows"] = new JsonArray(coins["rows"]![0]!.DeepClone());
        await File.WriteAllTextAsync(files["coins"], coins.ToJsonString(), Token);
        Assert.Equal(new SeedCounts(0, 0, 1), (await ApplyAsync(db, new() { ["coins"] = files["coins"] }))["coins"]);
    }

    [Fact]
    public async Task ChangedLinksValidateIncomingRowsIncludingManuallyProtectedFields()
    {
        await using var db = new ResearchDb(OwnerConnection);
        await ApplyAsync(db);
        await db.Database.ExecuteSqlRawAsync("UPDATE project_sources SET host='local' WHERE channel_id='project-1'", Token);
        var file = Fixture.Files()["project_sources"];
        var links = await ReadAsync(file);
        var saved = await SnapshotAsync(db);
        links["rows"]![0]!["host"] = "wrong";
        links["rows"]![1]!["proof"] = "changed";
        await File.WriteAllTextAsync(file, links.ToJsonString(), Token);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => ApplyAsync(db, new() { ["project_sources"] = file }));
        Assert.Equal("Invalid channel or market link", error.Message);
        Assert.Equal(saved, await SnapshotAsync(db));
        links["rows"]![0]!["host"] = "PROJECT.EXAMPLE.ORG";
        await File.WriteAllTextAsync(file, links.ToJsonString(), Token);
        Assert.Equal(new SeedCounts(0, 1, 5), (await ApplyAsync(db, new() { ["project_sources"] = file }))["project_sources"]);
        Assert.Equal("local", await db.ProjectSources.Where(p => p.ChannelId == "project-1").Select(p => p.Host).SingleAsync(Token));
        var one = links["rows"]![1]!.DeepClone();
        one["proof"] = "changed again";
        links["rows"] = new JsonArray(one);
        await File.WriteAllTextAsync(file, links.ToJsonString(), Token);
        Assert.Equal(new SeedCounts(0, 1, 0), (await ApplyAsync(db, new() { ["project_sources"] = file }))["project_sources"]);
    }

    [Fact]
    public async Task IncompleteCatalogRollsBackEvenWhenTotalRowCountsMatch()
    {
        var checks = new List<string>();
        var options = new DbContextOptionsBuilder<ResearchDb>().UseNpgsql(OwnerConnection)
            .LogTo((id, _) => id == RelationalEventId.CommandExecuted, data =>
            {
                if (data is CommandExecutedEventData command && command.Command.CommandText.StartsWith("SELECT", StringComparison.Ordinal))
                {
                    Assert.True(command.IsAsync);
                    checks.Add(command.Command.CommandText);
                }
            }).Options;
        await using var db = new ResearchDb(options);
        var empty = await SnapshotAsync(db);
        // Меняем уже записанные строки перед итоговой проверкой. Каждый случай нарушает одно условие.
        await using var connection = new NpgsqlConnection(OwnerConnection);
        await connection.OpenAsync(Token);
        foreach (var change in new[]
        {
            "UPDATE coins SET id=101 WHERE id=100",
            "UPDATE news_channels SET publisher='7' WHERE publisher='26'; UPDATE news_publishers SET selected=false WHERE id='26'",
            "DELETE FROM news_channels WHERE id='test-a'",
            "DELETE FROM project_sources WHERE channel_id='project-1'",
            "DELETE FROM news_directory",
        })
        {
            await using var inject = new NpgsqlCommand($"""
                CREATE OR REPLACE FUNCTION incomplete_catalog() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    {change};
                    RETURN NEW;
                END $$;
                CREATE OR REPLACE TRIGGER incomplete_catalog AFTER INSERT ON init_values
                    FOR EACH ROW WHEN (NEW.table_name='news_directory') EXECUTE FUNCTION incomplete_catalog()
                """, connection);
            await inject.ExecuteNonQueryAsync(Token);
            checks.Clear();
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => ApplyAsync(db));
            Assert.Equal("Incomplete initial catalog", error.Message);
            var catalog = checks.Where(sql => sql.StartsWith("SELECT EXISTS", StringComparison.Ordinal) &&
                sql.Contains("FROM news_directory", StringComparison.Ordinal));
            if (change.StartsWith("UPDATE coins", StringComparison.Ordinal))
            {
                Assert.Empty(catalog);
            }
            else
            {
                var query = Assert.Single(catalog);
                Assert.Contains("news_publishers", query);
                Assert.Contains("news_channels", query);
                Assert.Contains("project_sources", query);
            }
            Assert.Equal(empty, await SnapshotAsync(db));
        }
    }

    [Fact]
    public async Task InitialLoadRequiresAllFilesAndRollsBackAtEachStage()
    {
        await using var db = new ResearchDb(OwnerConnection);
        var files = Fixture.Files();
        var empty = await SnapshotAsync(db);
        Assert.Equal("[null, null, null, null, null, null, null, null]", empty);
        foreach (var table in files.Keys)
        {
            var partial = new Dictionary<string, string>(files);
            partial.Remove(table);
            await Assert.ThrowsAsync<InvalidDataException>(() => ApplyAsync(db, partial));
            Assert.Equal(empty, await SnapshotAsync(db));
        }

        // Имитация отказа в самой БД после начала записи, включая последний служебный шаг.
        foreach (var table in new[] { "coins", "instruments", "news_publishers", "news_channels", "project_sources", "news_directory", "init_state" })
        {
            await using var command = new NpgsqlConnection(OwnerConnection);
            await command.OpenAsync(Token);
            await using var fail = new NpgsqlCommand($"ALTER TABLE {table} ADD CONSTRAINT test_failure CHECK(false)", command);
            await fail.ExecuteNonQueryAsync(Token);
            var error = await Assert.ThrowsAsync<PostgresException>(() => ApplyAsync(db, files));
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
            Assert.Equal(empty, await SnapshotAsync(db));
            await using var fix = new NpgsqlCommand($"ALTER TABLE {table} DROP CONSTRAINT test_failure", command);
            await fix.ExecuteNonQueryAsync(Token);
        }

        var inserted = await ApplyAsync(db, files);
        Assert.Equal(new SeedCounts(100, 0, 0), inserted["coins"]);
        Assert.Equal(new SeedCounts(3, 0, 0), inserted["instruments"]);
        Assert.Equal(new SeedCounts(6, 0, 0), inserted["project_sources"]);
        Assert.Equal(new SeedCounts(1, 0, 0), inserted["news_directory"]);
        Assert.True(await db.Database.SqlQueryRaw<bool>("""
            SELECT (SELECT count(*)=29 FROM news_publishers WHERE selected)
                AND (SELECT count(*)=35 FROM news_channels c JOIN news_publishers p ON c.publisher=p.id WHERE p.selected)
                AND (SELECT count(*)=100 AND min(id)=1 AND max(id)=100
                    AND count(instrument_id)=3 FROM coins)
                AND (SELECT count(*)=6 FROM project_sources s
                    JOIN coins b ON s.asset='coin:'||b.id JOIN instruments i ON i.id=b.instrument_id
                    WHERE (b.id,i.symbol) IN ((3,'ATOMUSDT'),(2,'ETHUSDT')) AND i.symbol=s.symbol)
                AND (SELECT ready FROM init_state WHERE id=1) AS "Value"
            """).SingleAsync(Token));
        var saved = await SnapshotAsync(db);
        for (var n = 0; n < 2; n++)
        {
            var repeated = await ApplyAsync(db);
            foreach (var (table, count) in inserted)
            {
                Assert.Equal(new SeedCounts(0, 0, count.Inserted), repeated[table]);
            }
            Assert.Equal(saved, await SnapshotAsync(db));
        }
    }

    [Fact]
    public async Task InitialCoinSetRequiresExactlyOneHundredDistinctPositiveIdsAndFiveFields()
    {
        await using var db = new ResearchDb(OwnerConnection);
        var files = Fixture.Files();
        var original = await ReadAsync(files["coins"]);
        var empty = await SnapshotAsync(db);
        foreach (var change in new Action<JsonObject>[]
        {
            file => file["version"] = 1,
            file => file["rows"]!.AsArray().RemoveAt(99),
            file =>
            {
                var added = file["rows"]![99]!.DeepClone();
                added["id"] = 9100002;
                file["rows"]!.AsArray().Add(added);
            },
            file => file["rows"]![99]!["id"] = 1,
            file => file["rows"]![99]!["id"] = 0,
            file => file["rows"]![99]!["extra"] = "reject",
            file => file["rows"]![99]!.AsObject().Remove("network"),
            file => file["rows"]![99]!["address"] = "forbidden",
        })
        {
            var file = original.DeepClone().AsObject();
            change(file);
            await File.WriteAllTextAsync(files["coins"], file.ToJsonString(), Token);
            await Assert.ThrowsAsync<InvalidDataException>(() => ApplyAsync(db, files));
            Assert.Equal(empty, await SnapshotAsync(db));
        }

        // Изменение значения с допустимым типом выявляет независимая сверка с эталоном.
        var altered = original.DeepClone();
        altered["rows"]![80]!["name"] = "unexpected";
        await File.WriteAllTextAsync(files["coins"], altered.ToJsonString(), Token);
        await Migrator.Program.InitializeAsync(db, ["--directory", Fixture.Seed], NullLogger.Instance, Token);
        Assert.Equal(new long[] { 81 }, await db.Database.SqlQueryRaw<long>("""
            SELECT id FROM coins WHERE name <> 'Synthetic ' || (id-0)::text
            """).ToArrayAsync(Token));
    }

    [Fact]
    public async Task ChangedBatchProtectsManualEditsAndSkipsMissingRows()
    {
        await using var db = new ResearchDb(OwnerConnection);
        await ApplyAsync(db);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE news_channels SET enabled=false WHERE id='Bybit';
            UPDATE project_sources SET last_success=42;
            UPDATE news_publishers SET name='local' WHERE id='126';
            """, Token);
        var path = Path.GetTempFileName();
        try
        {
            var files = Fixture.Files();
            var publishers = await ReadAsync(files["news_publishers"]);
            var rows = publishers["rows"]!.AsArray();
            var local = rows.Single(p => (string?)p!["id"] == "126")!.DeepClone();
            var changed = rows.Single(p => (string?)p!["id"] == "127")!.DeepClone();
            var added = changed.DeepClone();
            local["name"] = "remote";
            changed["name"] = "new name";
            added["id"] = "new-publisher";
            publishers["rows"] = new JsonArray(local, changed, added);
            await File.WriteAllTextAsync(path, publishers.ToJsonString(), Token);
            files["news_publishers"] = path;
            var counts = await ApplyAsync(db, files);
            Assert.Equal(new SeedCounts(1, 1, 1), counts["news_publishers"]);
            Assert.Equal(0, counts["news_channels"].Updated);
            Assert.True(await db.Database.SqlQueryRaw<bool>("""
                SELECT (SELECT count(*)=30 FROM news_publishers WHERE selected)
                    AND (SELECT name='local' FROM news_publishers WHERE id='126')
                    AND (SELECT name='new name' FROM news_publishers WHERE id='127')
                    AND (SELECT NOT enabled AND NOT automatic FROM news_channels WHERE id='Bybit')
                    AND (SELECT bool_and(last_success=42) FROM project_sources) AS "Value"
                """).SingleAsync(Token));
            var saved = await SnapshotAsync(db);
            Assert.Equal(new SeedCounts(0, 0, 3), (await ApplyAsync(db, files))["news_publishers"]);
            Assert.Equal(saved, await SnapshotAsync(db));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task RepeatedReleaseCannotAdoptAManualDisableThroughAnUnrelatedField()
    {
        await using var db = new ResearchDb(OwnerConnection);
        await ApplyAsync(db);
        await db.Database.ExecuteSqlRawAsync("UPDATE news_channels SET enabled=false WHERE id='Bybit'", Token);
        var channelFile = await ReadAsync(Fixture.Files()["news_channels"]);
        var row = channelFile["rows"]!.AsArray().Single(r => (string?)r!["id"] == "Bybit")!;
        row["enabled"] = false;
        row["limitations"] = "new limits";
        var path = Path.GetTempFileName();
        try
        {
            var files = new Dictionary<string, string> { ["news_channels"] = path };
            await File.WriteAllTextAsync(path, channelFile.ToJsonString(), Token);
            Assert.Equal(new SeedCounts(0, 1, 39), (await ApplyAsync(db, files))["news_channels"]);
            row["enabled"] = true;
            await File.WriteAllTextAsync(path, channelFile.ToJsonString(), Token);
            Assert.Equal(new SeedCounts(0, 0, 40), (await ApplyAsync(db, files))["news_channels"]);
            Assert.True(await db.Database.SqlQueryRaw<bool>("""
                SELECT NOT enabled AND limitations='new limits' AS "Value" FROM news_channels WHERE id='Bybit'
                """).SingleAsync(Token));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task InvalidFilesAndMissingLastReferenceLeavePreviousCatalogReady()
    {
        await using var db = new ResearchDb(OwnerConnection);
        await ApplyAsync(db);
        var saved = await SnapshotAsync(db);
        var files = Fixture.Files();
        var changed = await ReadAsync(files["coins"]);
        changed["rows"]![0]!["name"] = "will roll back";
        var links = await ReadAsync(files["project_sources"]);
        var candidate = Path.GetTempFileName();
        var earlier = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(earlier, changed.ToJsonString(), Token);
            files["coins"] = earlier;
            files["project_sources"] = candidate;
            await Assert.ThrowsAsync<InvalidDataException>(() => ApplyAsync(db, new() { ["accounts"] = candidate }));
            File.Delete(candidate);
            await Assert.ThrowsAsync<FileNotFoundException>(() => ApplyAsync(db, files));
            await using (var locked = File.Open(candidate, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                await Assert.ThrowsAnyAsync<IOException>(() => ApplyAsync(db, files));
            }
            await File.WriteAllTextAsync(candidate, "{", Token);
            await Assert.ThrowsAnyAsync<System.Text.Json.JsonException>(() => ApplyAsync(db, files));
            foreach (var mutate in new Action<JsonArray>[]
            {
                rows => rows[0]!["last_success"] = 99,
                rows => rows[0]!["status"] = 99,
                rows => rows[0]!["host"] = "wrong.example.org",
                rows => rows[0]!["format"] = "rss",
                rows => rows[0]!["symbol"] = "WBTCUSDT",
                rows => rows[0]!["asset"] = "fixture:atom",
                rows => rows[0]!["asset"] = "coin:2",
                rows => rows.Add(rows[0]!.DeepClone()),
            })
            {
                var copy = links.DeepClone();
                mutate(copy["rows"]!.AsArray());
                await File.WriteAllTextAsync(candidate, copy.ToJsonString(), Token);
                await Assert.ThrowsAsync<InvalidDataException>(() => ApplyAsync(db, files));
                Assert.Equal(saved, await SnapshotAsync(db));
            }
            var invalid = links.DeepClone();
            invalid["rows"]![0]!["channel_id"] = "missing";
            await File.WriteAllTextAsync(candidate, invalid.ToJsonString(), Token);
            var failure = await Assert.ThrowsAsync<PostgresException>(() => ApplyAsync(db, files));
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, failure.SqlState);
            Assert.Equal(saved, await SnapshotAsync(db));
            invalid["rows"]![0]!["channel_id"] = "Bybit";
            await File.WriteAllTextAsync(candidate, invalid.ToJsonString(), Token);
            await Assert.ThrowsAsync<InvalidDataException>(() => ApplyAsync(db, files));
            Assert.Equal(saved, await SnapshotAsync(db));
            await File.WriteAllTextAsync(candidate, links.ToJsonString(), Token);
            Assert.Equal(new SeedCounts(0, 1, 99), (await ApplyAsync(db, files))["coins"]);
        }
        finally
        {
            File.Delete(candidate);
            File.Delete(earlier);
        }
    }
}
