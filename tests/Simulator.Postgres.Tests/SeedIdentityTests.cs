using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Simulator.Application.Storage;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed class SeedIdentityTests : TestDatabase
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<SeedCounts> ApplyAsync(ResearchDb db, string table, object row)
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { version = 1, rows = new[] { row } }), Token);
            var totals = await DirectoryInitializer.InitializeAsync(db, new Dictionary<string, string> { [table] = path },
                NullLogger.Instance, Token);
            return totals[table];
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task NeitherSeededNorLocallyCreatedInstrumentCanBeReassigned()
    {
        await using var db = new ResearchDb(OwnerConnection);
        var seed = new { id = -100L, exchange = "Bybit", market = "linear", symbol = "SYNTHUSDT" };
        Assert.Equal(new SeedCounts(1, 0, 0), await ApplyAsync(db, "instruments", seed));
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO instruments(id,exchange,market,symbol) VALUES (101,'Bybit','linear','LOCALUSDT')
            """, Token);
        foreach (var original in new[] { seed, seed with { id = 101L, symbol = "LOCALUSDT" } })
        {
            foreach (var changed in new[]
            {
                original with { exchange = "Other" },
                original with { market = "spot" },
                original with { symbol = "OTHERUSDT" },
            })
            {
                await Assert.ThrowsAsync<InvalidDataException>(() => ApplyAsync(db, "instruments", changed));
            }
            Assert.Equal(new SeedCounts(0, 0, 1), await ApplyAsync(db, "instruments", original));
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
