using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Simulator.Application.Storage.Database;
using Simulator.Application.Storage.Seeding;
using Simulator.Application.Storage.Repositories;

namespace Simulator.Postgres.Tests;

public sealed class SeedIdentityTests : TestDatabase
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<SeedCounts> ApplyAsync(ResearchDb db, string table, object row)
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { version = table switch { "coins" => 4, "instruments" or "project_sources" => 2, _ => 1 }, rows = new[] { row } }), Token);
            var totals = await DirectoryInitializer.InitializeAsync(db, new Dictionary<string, string> { [table] = path },
                NullLogger.Instance, Token);
            return totals[table];
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(1L)]
    public async Task ExplicitSeedIdCannotTakeTheNextGeneratedInstrument(long id)
    {
        await using var db = new ResearchDb(OwnerConnection);
        var seed = new { id, exchange = "Bybit", market = "linear", symbol = "SOLUSDT" };
        await Assert.ThrowsAsync<InvalidDataException>(() => ApplyAsync(db, "instruments", seed));
        await using var transaction = await db.Database.BeginTransactionAsync(Token);
        var created = await InstrumentStore.GetOrCreateAsync(db, "XRPUSDT", Token);
        Assert.True(created.Id > 0);
        await transaction.CommitAsync(Token);
        var match = SyntheticDirectory.Instrument(created.Symbol);
        Assert.Equal(new SeedCounts(0, 0, 1), await ApplyAsync(db, "instruments", match));
    }

    [Fact]
    public async Task CoinIdentitySurvivesReorderingAndDuplicateRejection()
    {
        await using var db = new ResearchDb(OwnerConnection);
        await db.Database.ExecuteSqlRawAsync("INSERT INTO coins(symbol,name) VALUES ('EXTRA','Extra')", Token);
        const string snapshot = """
            SELECT jsonb_agg(c ORDER BY id)::text AS "Value" FROM coins c
            """;
        var before = await db.Database.SqlQueryRaw<string>(snapshot).SingleAsync(Token);
        var path = Fixture.Files()["coins"];
        var input = new Dictionary<string, string> { ["coins"] = path };
        var file = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path, Token))!;
        var rows = new System.Text.Json.Nodes.JsonArray(file["rows"]!.AsArray()
            .Reverse().Select(row => row!.DeepClone()).ToArray());
        file["rows"] = rows;
        await File.WriteAllTextAsync(path, file.ToJsonString(), Token);
        var counts = await DirectoryInitializer.InitializeAsync(db, input, NullLogger.Instance, Token);
        Assert.Equal(new SeedCounts(0, 0, 100), counts["coins"]);
        Assert.Equal(before, await db.Database.SqlQueryRaw<string>(snapshot).SingleAsync(Token));
        rows[0]!["name"] = "must roll back";
        rows[99]!["id"] = 99;
        await File.WriteAllTextAsync(path, file.ToJsonString(), Token);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            DirectoryInitializer.InitializeAsync(db, input, NullLogger.Instance, Token));
        Assert.Equal(before, await db.Database.SqlQueryRaw<string>(snapshot).SingleAsync(Token));
        Assert.True(await db.Database.SqlQueryRaw<bool>("""
            SELECT count(*)=101 AND count(*) FILTER (WHERE
                (id,symbol) IN ((1,'BTC'),(2,'ETH'),(101,'EXTRA')))=3 AS "Value"
            FROM coins
            """).SingleAsync(Token));
    }

    [Fact]
    public async Task InstrumentIdentityUsesAllThreeFieldsAndReusesGeneratedIds()
    {
        await using var db = new ResearchDb(OwnerConnection);
        var linear = SyntheticDirectory.Instrument("SYNTHUSDT");
        var spot = new { exchange = "Bybit", market = "spot", symbol = "SYNTHUSDT" };
        var other = new { exchange = "Other", market = "linear", symbol = "SYNTHUSDT" };
        foreach (var seed in new[] { linear, spot, other })
        {
            Assert.Equal(new SeedCounts(1, 0, 0), await ApplyAsync(db, "instruments", seed));
            Assert.Equal(new SeedCounts(0, 0, 1), await ApplyAsync(db, "instruments", seed));
        }
        Assert.True(await db.Database.SqlQueryRaw<bool>("""
            SELECT count(*)=3 AND count(DISTINCT id)=3 AND bool_and(id>0) AS "Value"
            FROM instruments WHERE symbol='SYNTHUSDT'
            """).SingleAsync(Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PublisherResetRequiresFreshChannelProof(bool includeChannels)
    {
        await using var db = new ResearchDb(OwnerConnection);
        var files = Fixture.Files();
        var publishers = await File.ReadAllTextAsync(files["news_publishers"], Token);
        var channels = await File.ReadAllTextAsync(files["news_channels"], Token);
        var publisherFile = Path.GetTempFileName();
        var channelFile = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(publisherFile, publishers.Replace("Synthetic Fed", "Updated Fed"), Token);
            await File.WriteAllTextAsync(channelFile, channels.Replace("2024-01-01T00:00:00", "2024-01-02T00:00:00"), Token);
            var batch = new Dictionary<string, string> { ["news_publishers"] = publisherFile };
            if (includeChannels)
            {
                batch.Add("news_channels", channelFile);
            }
            await db.Database.ExecuteSqlRawAsync("UPDATE news_channels SET enabled=false WHERE id='Fed'", Token);
            for (var pass = 0; pass < 2; pass++)
            {
                await DirectoryInitializer.InitializeAsync(db, batch, NullLogger.Instance, Token);
                Assert.True(await db.Database.SqlQueryRaw<bool>("""
                    SELECT verification='pending' AND NOT automatic AND proof IS NULL AND NOT enabled AS "Value"
                    FROM news_channels WHERE id='Fed'
                    """).SingleAsync(Token));
            }
            using var document = JsonDocument.Parse(channels);
            var fed = document.RootElement.GetProperty("rows").EnumerateArray()
                .Single(row => row.GetProperty("id").GetString() == "Fed");
            var updated = JsonSerializer.Deserialize<Dictionary<string, object>>(fed)!;
            updated["checked_at"] = "2026-12-24T00:00:00Z";
            updated["proof"] = "new proof";
            Assert.Equal(new SeedCounts(0, 1, 0), await ApplyAsync(db, "news_channels", updated));
            Assert.True(await db.Database.SqlQueryRaw<bool>("""
                SELECT verification='verified' AND automatic AND proof='new proof' AND NOT enabled AS "Value"
                FROM news_channels WHERE id='Fed'
                """).SingleAsync(Token));
        }
        finally
        {
            File.Delete(publisherFile);
            File.Delete(channelFile);
        }
    }

    [Fact]
    public async Task ChangedAddressRequiresSeparateVerificationAndPreservesPreviousEvidence()
    {
        await using var db = new ResearchDb(OwnerConnection);
        var channel = new
        {
            id = "tested", publisher = "127", format = "rss", url = "https://example.org/old", topic = "test",
            enabled = true, parameters = new { }, verification = "verified", checked_at = "2026-01-01T00:00:00Z",
            automatic = true, proof = "original proof", limitations = "initial",
        };
        Assert.Equal(new SeedCounts(1, 0, 0), await ApplyAsync(db, "news_channels", channel));
        await db.Database.ExecuteSqlRawAsync("UPDATE news_channels SET enabled=false WHERE id='tested'", Token);
        var moved = channel with { url = "https://example.org/new" };
        Assert.Equal(new SeedCounts(0, 1, 0), await ApplyAsync(db, "news_channels", moved));
        var pending = await db.Database.SqlQueryRaw<Guid>("""
            SELECT revision AS "Value" FROM news_channels WHERE id='tested' AND verification='pending'
              AND checked_at IS NULL AND proof IS NULL AND NOT automatic AND NOT enabled
            """).SingleAsync(Token);
        Assert.Equal(new SeedCounts(0, 0, 1), await ApplyAsync(db, "news_channels", moved));
        Assert.Equal(pending, await db.Database.SqlQueryRaw<Guid>("""
            SELECT revision AS "Value" FROM news_channels WHERE id='tested'
            """).SingleAsync(Token));
        var confirmed = moved with { checked_at = "2026-01-02T00:00:00Z", proof = "new proof" };
        Assert.Equal(new SeedCounts(0, 1, 0), await ApplyAsync(db, "news_channels", confirmed));
        Assert.Equal(new SeedCounts(0, 0, 1), await ApplyAsync(db, "news_channels", confirmed));
        Assert.True(await db.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS(SELECT FROM news_channels WHERE id='tested' AND url='https://example.org/new'
                AND verification='verified' AND proof='new proof' AND automatic AND NOT enabled
                AND checked_at='2026-01-02T00:00:00Z')
              AND EXISTS(SELECT FROM news_channel_history WHERE id='tested' AND url='https://example.org/old'
                AND verification='verified' AND proof='original proof' AND NOT enabled
                AND checked_at='2026-01-01T00:00:00Z') AS "Value"
            """).SingleAsync(Token));
    }
}
