using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Simulator.Persistence.Database;
using Simulator.Persistence.Seeding;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed class SeedBatchTests : TestDatabase
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<SeedCounts> ApplyAsync(ResearchDb db, string name, params object[] rows)
    {
        var path = Fixture.Files()[name];
        var table = SeedTable.Ordered.Single(t => t.Name == name);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { version = table.Version, rows }), Token);
        return (await DirectoryInitializer.InitializeAsync(db, new Dictionary<string, string> { [name] = path },
            NullLogger.Instance, Token))[name];
    }

    private static Task<string> SnapshotAsync(ResearchDb db) =>
        db.Database.SqlQueryRaw<string>("""
            SELECT jsonb_build_array(
                (SELECT jsonb_agg(c ORDER BY c.id) FROM news_channels c),
                (SELECT jsonb_agg(h ORDER BY h.revision) FROM news_channel_history h),
                (SELECT jsonb_agg(v ORDER BY v.table_name,v.row_key) FROM init_values v),
                (SELECT generation FROM news_directory))::text AS "Value"
            """).SingleAsync(Token);

    private static object Channel(string id, object parameters, string? time = "2024-01-01T03:00:00+03:00",
        string topic = "item", string proof = "ok") => new
    {
        id, publisher = "127", format = "rss", url = "https://example.org/" + id, topic,
        enabled = true, parameters, verification = time == null ? "pending" : "verified",
        checked_at = time, automatic = time != null, proof = time == null ? null : proof, limitations = "limits",
    };

    [Fact]
    public async Task DuplicateAlternateKeyStillReturnsPostgresViolationAndRollsBack()
    {
        await using var db = new ResearchDb(OwnerConnection);
        var before = await SnapshotAsync(db);
        var copy = JsonSerializer.SerializeToNode(Channel("duplicate-b", new { }))!.AsObject();
        copy["url"] = "https://example.org/duplicate-a";
        var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            ApplyAsync(db, "news_channels", Channel("duplicate-a", new { }), copy));
        Assert.Equal(Npgsql.PostgresErrorCodes.UniqueViolation, error.SqlState);
        Assert.Equal("news_channels_publisher_url_topic_key", error.ConstraintName);
        Assert.Equal(before, await SnapshotAsync(db));
    }

    [Fact]
    public async Task SeedDoesNotSaveOrDetachPendingChangesFromCaller()
    {
        await using var db = new ResearchDb(OwnerConnection);
        await ApplyAsync(db, "news_channels", Channel("owned", new { }));
        var tracked = await db.NewsChannels.SingleAsync(c => c.Id == "owned", Token);
        tracked.Limitations = "pending caller edit";
        await ApplyAsync(db, "news_channels", Channel("owned", new { }, proof: "updated"));
        Assert.Equal(EntityState.Modified, db.Entry(tracked).State);
        Assert.Equal("pending caller edit", tracked.Limitations);
        var actual = await db.NewsChannels.AsNoTracking().SingleAsync(c => c.Id == "owned", Token);
        Assert.Equal("limits", actual.Limitations);
        Assert.Equal("updated", actual.Proof);
        Assert.NotEqual(tracked.Revision, actual.Revision);
    }

    [Fact]
    public async Task AlternateKeysAndParametersChangeTogetherAndHistoryKeepsExactDatabaseValues()
    {
        await using var db = new ResearchDb(OwnerConnection);
        var precise = JsonNode.Parse("""{"number":123456789012345678901234567890.000001,"text":"точно"}""")!;
        await ApplyAsync(db, "news_channels",
            Channel("exact-a", precise, "0001-01-01T00:00:00Z"),
            Channel("exact-b", precise, "2024-01-01T01:00:00.123456+01:00"));
        var before = await db.Database.SqlQueryRaw<string>("""
            SELECT to_jsonb(c)::text AS "Value" FROM news_channels c WHERE id IN ('exact-a','exact-b') ORDER BY id
            """).ToArrayAsync(Token);
        Assert.Contains("0001-01-01", before[0]);
        Assert.Contains(".123456", before[1]);
        Assert.Contains("123456789012345678901234567890.000001", before[0]);
        var rows = new[] { Channel("exact-a", new { x = 1 }, topic: "alpha"), Channel("exact-b", new { x = 2 }, topic: "beta") };
        Assert.Equal(new SeedCounts(0, 2, 0), await ApplyAsync(db, "news_channels", rows));
        var archived = await db.Database.SqlQueryRaw<string>("""
            SELECT (to_jsonb(h) - 'archived_at')::text AS "Value"
            FROM news_channel_history h WHERE id IN ('exact-a','exact-b') ORDER BY id
            """).ToArrayAsync(Token);
        Assert.Equal(before, archived);
        var result = await db.NewsChannels.Where(c => c.Id.StartsWith("exact-")).OrderBy(c => c.Id).ToArrayAsync(Token);
        Assert.Equal(["alpha", "beta"], result.Select(c => c.Topic));
        Assert.Equal([1, 2], result.Select(c => JsonNode.Parse(c.Parameters)!["x"]!.GetValue<int>()));
        Assert.Equal(new SeedCounts(0, 0, 2), await ApplyAsync(db, "news_channels", rows));
    }

    [Fact]
    public async Task CancellationAfterPublisherUpdateRollsBackArchiveAndBaseline()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var options = new DbContextOptionsBuilder<ResearchDb>().UseNpgsql(OwnerConnection)
            .LogTo((id, _) => id == RelationalEventId.CommandExecuted, data =>
            {
                if (data is CommandExecutedEventData command &&
                    command.Command.CommandText.StartsWith("UPDATE news_publishers", StringComparison.Ordinal))
                {
                    cancel.Cancel();
                }
            }).Options;
        await using var db = new ResearchDb(options);
        var path = Fixture.Files()["news_publishers"];
        var files = new Dictionary<string, string> { ["news_publishers"] = path };
        var original = await File.ReadAllTextAsync(path, Token);
        await File.WriteAllTextAsync(path, original.Replace("Synthetic Fed", "Revised Fed"), Token);
        var before = await SnapshotAsync(db);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            DirectoryInitializer.InitializeAsync(db, files, NullLogger.Instance, cancel.Token));
        Assert.True(cancel.IsCancellationRequested);
        Assert.Equal(before, await SnapshotAsync(db));
        Assert.True(await db.NewsPublishers.AnyAsync(p => p.Name == "Synthetic Fed", Token));
        var result = await DirectoryInitializer.InitializeAsync(db, files, NullLogger.Instance, Token);
        Assert.Equal(1, result["news_publishers"].Updated);
    }

    [Fact]
    public async Task CommandsDependOnFieldGroupsAndNotRowCount()
    {
        var commands = new List<string>();
        var options = new DbContextOptionsBuilder<ResearchDb>().UseNpgsql(OwnerConnection)
            .LogTo((id, _) => id == RelationalEventId.CommandExecuted, data =>
            {
                if (data is CommandExecutedEventData command)
                {
                    Assert.True(command.IsAsync);
                    commands.Add(command.Command.CommandText);
                }
            }).Options;
        await using var db = new ResearchDb(options);
        int? count = null;
        foreach (var size in new[] { 1, 50 })
        {
            var ids = Enumerable.Range(1, size).Select(i => $"size-{size}-{i}").ToArray();
            await ApplyAsync(db, "news_channels", ids.Select(i => Channel(i, new { })).ToArray());
            commands.Clear();
            var changed = ids.Select(i => Channel(i, new { }, proof: "new")).ToArray();
            Assert.Equal(new SeedCounts(0, size, 0), await ApplyAsync(db, "news_channels", changed));
            count ??= commands.Count;
            Assert.Equal(count.Value, commands.Count);
            var update = Assert.Single(commands, sql => sql.StartsWith("UPDATE news_channels", StringComparison.Ordinal));
            Assert.Contains("proof =", update);
            Assert.Contains("revision =", update);
            Assert.DoesNotContain("verification =", update);
            Assert.Single(commands, sql => sql.StartsWith("UPDATE init_values", StringComparison.Ordinal));
            commands.Clear();
            Assert.Equal(new SeedCounts(0, 0, size), await ApplyAsync(db, "news_channels", changed));
            Assert.DoesNotContain(commands, sql => sql.StartsWith("UPDATE ", StringComparison.Ordinal) ||
                sql.StartsWith("INSERT ", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("""{"x":"bad\u0000name"}""")]
    [InlineData("""{"x":1e131072}""")]
    [InlineData("""{"x":1e-16384}""")]
    public async Task InvalidProtectedValueRejectsEntireBatch(string json)
    {
        await using var db = new ResearchDb(OwnerConnection);
        await ApplyAsync(db, "news_channels", Channel("protected", new { }));
        await db.Database.ExecuteSqlRawAsync("""UPDATE news_channels SET parameters=jsonb_build_object('manual',true) WHERE id='protected'""", Token);
        var before = await SnapshotAsync(db);
        var invalid = Channel("protected", JsonNode.Parse(json)!);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ApplyAsync(db, "news_channels", Channel("otherwise-valid", new { }), invalid));
        Assert.Equal(before, await SnapshotAsync(db));
    }

    [Fact]
    public async Task CompositeKeysAcrossBatchesRemainIdempotent()
    {
        await using var db = new ResearchDb(OwnerConnection);
        var instruments = Enumerable.Range(1, 513)
            .Select(i => new { exchange = "sample", market = "spot", symbol = $"pair-{i}" }).ToArray();
        Assert.Equal(new SeedCounts(513, 0, 0), await ApplyAsync(db, "instruments", instruments));
        Assert.Equal(new SeedCounts(0, 0, 513), await ApplyAsync(db, "instruments", instruments.Reverse().ToArray()));
    }

    [Fact]
    public async Task KeysAndServerFieldsMatchStoredJsonb()
    {
        await using var db = new ResearchDb(OwnerConnection);
        var instrument = new { exchange = "Би🪙", market = "a\\b", symbol = "C\"D\t+" };
        Assert.Equal(new SeedCounts(1, 0, 0), await ApplyAsync(db, "instruments", instrument));
        Assert.Equal(new SeedCounts(0, 0, 1), await ApplyAsync(db, "instruments", instrument));
        Assert.True(await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM init_values WHERE table_name='instruments'
                AND row_key=jsonb_build_array({instrument.exchange}::text,{instrument.market}::text,{instrument.symbol}::text)::text
                AND NOT payload ? 'id')
                AND (SELECT bool_and(payload->'revision'='null') FROM init_values WHERE table_name='news_channels')
                AND (SELECT bool_and(payload->'last_success'='null') FROM init_values WHERE table_name='project_sources')
                AND (SELECT payload=jsonb_build_object('singleton',true,'storage_id',NULL,'generation',NULL)
                     FROM init_values WHERE table_name='news_directory') AS "Value"
            """).SingleAsync(Token));
    }

    [Fact]
    public async Task ExactUpdateGroupsPreserveHistoryAndJsonSemantics()
    {
        await using var db = new ResearchDb(OwnerConnection);
        var ids = Enumerable.Range(1, 12).Select(i => $"batch-{i}").ToArray();
        var original = JsonNode.Parse("""{"number":1,"values":[1,2]}""")!;
        var same = JsonNode.Parse("""{"values":[1,2],"number":1.0}""")!;
        var reordered = JsonNode.Parse("""{"values":[2,1],"number":1}""")!;
        var generation = await db.NewsDirectory.Select(x => x.Generation).SingleAsync(Token);
        Assert.Equal(new SeedCounts(12, 0, 0), await ApplyAsync(db, "news_channels", ids.Select(i => Channel(i, original)).ToArray()));
        Assert.Equal(new SeedCounts(0, 0, 12), await ApplyAsync(db, "news_channels",
            ids.Select(i => Channel(i, same, "2024-01-01T00:00:00.0000004Z")).ToArray()));
        var changes = ids.Select((id, i) => i < 6 ? Channel(id, reordered) : Channel(id, same, proof: "new")).ToArray();
        Assert.Equal(new SeedCounts(0, 12, 0), await ApplyAsync(db, "news_channels", changes));
        Assert.Equal(generation + 3, await db.NewsDirectory.Select(x => x.Generation).SingleAsync(Token));
        Assert.Equal(12, await db.NewsChannelHistory.CountAsync(h => ids.Contains(h.Id), Token));
        Assert.Equal(6, await db.NewsChannels.CountAsync(c => ids.Contains(c.Id) && c.Verification == "pending", Token));
        var snapshot = await SnapshotAsync(db);
        Assert.Equal(new SeedCounts(0, 0, 12), await ApplyAsync(db, "news_channels", changes));
        Assert.Equal(snapshot, await SnapshotAsync(db));
        Assert.True(await db.Database.SqlQueryRaw<bool>("""
            SELECT bool_and(h.revision<>c.revision AND h.proof='ok'
                AND v.payload->'parameters'=c.parameters AND v.payload->>'verification'=c.verification
                AND (v.payload ? '_recheckAfter')=(c.verification='pending'))
            AS "Value" FROM news_channel_history h JOIN news_channels c ON c.id=h.id
            JOIN init_values v ON v.table_name='news_channels' AND v.row_key=jsonb_build_array(c.id)::text
            WHERE h.id LIKE 'batch-%'
            """).SingleAsync(Token));
    }

    [Fact]
    public async Task RecheckUsesLatestThresholdAndPostgresPrecision()
    {
        await using var db = new ResearchDb(OwnerConnection);
        const string id = "gate";
        Task<SeedCounts> Send(string? time, string topic) => ApplyAsync(db, "news_channels", Channel(id, new { }, time, topic));
        await Send(null, "old");
        await Send(null, "moved");
        Assert.True(await db.Database.SqlQueryRaw<bool>("""
            SELECT payload->'_recheckAfter'='null' AS "Value" FROM init_values
            WHERE table_name='news_channels' AND row_key='["gate"]'
            """).SingleAsync(Token));
        Assert.Equal(new SeedCounts(0, 1, 0), await Send("2024-04-01T00:00:00.1234567Z", "moved"));
        await Send("2024-03-01T00:00:00Z", "again");
        await Send("2024-02-01T00:00:00Z", "last");
        var snapshot = await SnapshotAsync(db);
        foreach (var time in new[] { "2024-03-01T00:00:00Z", "2024-04-01T03:00:00.123457+03:00" })
        {
            Assert.Equal(new SeedCounts(0, 0, 1), await Send(time, "last"));
        }
        Assert.Equal(snapshot, await SnapshotAsync(db));
        Assert.Equal(new SeedCounts(0, 1, 0), await Send("2024-04-01T00:00:00.123458Z", "last"));
        Assert.True(await db.Database.SqlQueryRaw<bool>("""
            SELECT NOT payload ? '_recheckAfter' AND payload->>'checked_at'='2024-04-01T00:00:00.123458+00:00'
            AS "Value" FROM init_values WHERE table_name='news_channels' AND row_key='["gate"]'
            """).SingleAsync(Token));
    }
}
