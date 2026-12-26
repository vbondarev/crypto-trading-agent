using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;
using Simulator.Persistence.Database;
using Simulator.Persistence.Seeding;

namespace Simulator.Postgres.Tests;

public sealed class CoinNetworkTests : TestDatabase
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<SeedCounts> ApplyAsync(string network, long id = 4, string name = "Synthetic 4", string symbol = "TEST4")
    {
        // Составляем вход как текст, чтобы не потерять дубли до чтения самим импортом.
        var path = Path.Combine(Fixture.Seed, Guid.NewGuid().ToString("N") + ".json");
        var data = $$"""
            {"version":4,"rows":[
                {"id":{{id}},"name":{{JsonSerializer.Serialize(name)}},"symbol":{{JsonSerializer.Serialize(symbol)}},"instrument":null,"network":{{network}}}
            ]}
            """;
        await File.WriteAllTextAsync(path, data, Token);
        await using var db = new ResearchDb(OwnerConnection);
        var counts = await DirectoryInitializer.InitializeAsync(db, new Dictionary<string, string> { ["coins"] = path },
            NullLogger.Instance, Token);
        return counts["coins"];
    }

    [Fact]
    public async Task RawNetworkMustBeAnObjectOfUniqueCanonicalKeysAndContractsOrNull()
    {
        foreach (var invalid in new[]
        {
            "null", "[]", "1", "\"test-net\"", """{"Test-net":null}""", """{" test-net":null}""",
            """{"1chain":"addr"}""", """{"test_net":null}""", """{"кириллица":"addr"}""",
            """{"new":""}""", """{"new":" "}""", """{"new":"x\ny"}""", """{"new":false}""",
            """{"new":3}""", """{"new":[]}""", """{"new":{"address":"addr"}}""",
        })
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => ApplyAsync(invalid));
        }
        foreach (var duplicate in new[]
        {
            """{"new":"One","new":"Two"}""", """{"new":null,"new":null}""", """{"new":null,"n\u0065w":"Two"}""",
        })
        {
            await Assert.ThrowsAnyAsync<JsonException>(() => ApplyAsync(duplicate));
        }
        await using var db = new ResearchDb(OwnerConnection);
        foreach (var json in new[] { "null", "[]", """{"Upper":null}""", """{"new":false}""" })
        {
            var violation = await Assert.ThrowsAsync<PostgresException>(() =>
                db.Coins.Where(c => c.Id == 4).ExecuteUpdateAsync(s => s.SetProperty(c => c.Network, json), Token));
            Assert.Equal(PostgresErrorCodes.CheckViolation, violation.SqlState);
            Assert.Equal("networks_valid", violation.ConstraintName);
        }
        Assert.True(await db.Database.SqlQueryRaw<bool>("""
            SELECT network=jsonb_build_object('test-net','Contract-AbC') AS "Value" FROM coins WHERE id=4
            """).SingleAsync(Token));
    }

    [Fact]
    public async Task ParallelMergePreservesManualAdditionsAndRemovalsOutsideBaselines()
    {
        await using var db = new ResearchDb(OwnerConnection);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE coins SET network=jsonb_build_object('local','Kept','manual',NULL) WHERE id=4
            """, Token);
        const string first = """{"test-net":"Contract-AbC","local":"Kept","net2":null,"other-net":"0xFaB"}""";
        const string second = """{"net2":null,"other-net":"0xFaB","local":"Kept","test-net":"Contract-AbC"}""";
        var changes = await Task.WhenAll(ApplyAsync(first), ApplyAsync(second));
        Assert.Contains(new SeedCounts(0, 1, 0), changes);
        Assert.Contains(new SeedCounts(0, 0, 1), changes);
        Assert.Equal(new SeedCounts(0, 0, 1), await ApplyAsync("{}"));
        Assert.Equal(new SeedCounts(0, 0, 1), await ApplyAsync(second));
        Assert.True(await db.Database.SqlQueryRaw<bool>("""
            SELECT (SELECT network=jsonb_build_object('net2',NULL,'other-net','0xFaB','local','Kept','manual',NULL)
                    FROM coins WHERE id=4)
               AND (SELECT payload->'network'=jsonb_build_object('test-net','Contract-AbC','net2',NULL,'other-net','0xFaB')
                    FROM init_values WHERE table_name='coins' AND row_key='[4]') AS "Value"
            """).SingleAsync(Token));
    }

    [Fact]
    public async Task FirstNetworkImportDoesNotClaimUnchangedFieldsOfAnExistingCoin()
    {
        await using var db = new ResearchDb(OwnerConnection);
        const string localNetwork = """{"local":"Kept"}""";
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO coins(symbol,name,network)
            VALUES ('LOCAL4','Local coin',{localNetwork}::jsonb)
            """, Token);

        Assert.Equal(new SeedCounts(0, 1, 0), await ApplyAsync("""{"new-net":null}""", 101, "Local coin", "LOCAL4"));
        Assert.Equal(new SeedCounts(0, 0, 1), await ApplyAsync("""{"new-net":null}""", 101, "Seed name", "LOCAL4"));
        const string mergedNetwork = """{"local":"Kept","new-net":null}""";
        const string baseline = """{"network":{"new-net":null}}""";
        Assert.True(await db.Database.SqlQuery<bool>($"""
            SELECT (SELECT name='Local coin' AND network={mergedNetwork}::jsonb
                    FROM coins WHERE id=101)
               AND (SELECT payload={baseline}::jsonb
                    FROM init_values WHERE table_name='coins' AND row_key='[101]') AS "Value"
            """).SingleAsync(Token));
    }

    [Fact]
    public async Task ContractMustAgreeWithBothExistingKeysAndPreviousBaselineBeforeAnyWrite()
    {
        await using var db = new ResearchDb(OwnerConnection);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE coins SET network=jsonb_build_object('local','Kept','manual',NULL) WHERE id=4
            """, Token);
        foreach (var conflicting in new[]
        {
            """{"added":null,"test-net":"Contract-abc"}""", """{"added":null,"test-net":null}""",
            """{"added":null,"local":null}""", """{"added":null,"local":"kept"}""", """{"added":null,"manual":"addr"}""",
        })
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => ApplyAsync(conflicting));
        }
        Assert.True(await db.Database.SqlQueryRaw<bool>("""
            SELECT (SELECT network=jsonb_build_object('local','Kept','manual',NULL) FROM coins WHERE id=4)
               AND (SELECT payload->'network'=jsonb_build_object('test-net','Contract-AbC')
                    FROM init_values WHERE table_name='coins' AND row_key='[4]') AS "Value"
            """).SingleAsync(Token));
    }
}
