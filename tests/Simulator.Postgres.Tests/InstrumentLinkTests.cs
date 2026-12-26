using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Simulator.Contracts.Studies;
using Xunit;
using Simulator.Persistence.Database;
using Simulator.Persistence.Entities;
using Simulator.Persistence.Seeding;

namespace Simulator.Postgres.Tests;

public sealed class InstrumentLinkTests : TestDatabase
{
    protected override bool InitializeDirectory => false;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Task<IReadOnlyDictionary<string, SeedCounts>> ApplyAsync(ResearchDb db) =>
        DirectoryInitializer.InitializeAsync(db, Fixture.Files(), NullLogger.Instance, Token);

    private async Task ConfigureChannelsAsync(ResearchDb db)
    {
        await db.ProjectSources.ExecuteUpdateAsync(s => s.SetProperty(x => x.LastSuccess, 42L), Token);
        await SupplyAsync(db, "news_channels", rows =>
        {
            foreach (var channel in rows.OfType<System.Text.Json.Nodes.JsonObject>())
            {
                var id = channel["id"]!.GetValue<string>();
                if (id is "project-1" or "project-2" or "project-3" or "project-4")
                {
                    channel["automatic"] = true;
                    channel["verification"] = "verified";
                    channel["enabled"] = id != "project-2";
                }
            }
        }, Token);
    }

    [Theory]
    [InlineData("ATOMUSDT", "project-1", "coin:3")]
    [InlineData("ETHUSDT", "project-4", "coin:2")]
    public async Task VerifiedLinksUseActualInstrumentAndKeepStudyAndLocalRestrictions(
        string symbol, string channel, string asset)
    {
        await using var db = new ResearchDb(OwnerConnection);
        var existing = new InstrumentRow { Symbol = "ATOMUSDT", Exchange = "Bybit", Market = "linear" };
        db.Add(existing);
        await db.SaveChangesAsync(Token);
        Assert.Equal(new SeedCounts(6, 0, 0), (await ApplyAsync(db))["project_sources"]);
        var store = Stores();
        var start = new DateTimeOffset(2024, 6, 1, 0, 0, 0, TimeSpan.Zero);
        var form = new Conditions(symbol, "LONG", start, start.AddDays(1), 50, 500, 5, 50, 10, 10, 20);
        var run = (await store.Research.Create("link", JsonSerializer.SerializeToElement(form), form, _ => Task.FromResult("v"),
            owner: "owner", profile: Guid.NewGuid(), token: Token)).Run!;
        var id = Guid.Parse(run.Id);
        var before = await store.News.SelectNewsAsync(symbol, Token, id);
        Assert.DoesNotContain(before.Channels, item => item.Category == "project");
        await ConfigureChannelsAsync(db);
        Assert.Equal(new SeedCounts(0, 0, 6), (await ApplyAsync(db))["project_sources"]);
        Assert.All((await ApplyAsync(db)).Values, count => Assert.Equal(0, count.Inserted + count.Updated));
        Assert.True(await db.Database.SqlQuery<bool>($"""
            SELECT (SELECT count(*)=3 AND bool_and(id>0) FROM instruments)
                AND (SELECT instrument_id={existing.Id} FROM coins WHERE id=3)
                AND (SELECT (payload->>'instrument_id')::bigint={existing.Id} FROM init_values
                    WHERE table_name='coins' AND row_key='[3]')
                AND (SELECT i.symbol={symbol} FROM research_runs r JOIN instruments i ON i.id=r.instrument_id WHERE r.id={id})
                AND (SELECT count(*)=6 AND count(*) FILTER (WHERE symbol='ETHUSDT' AND asset='coin:2')=3
                    AND count(*) FILTER (WHERE symbol='ATOMUSDT' AND asset='coin:3')=3
                    AND count(*) FILTER (WHERE last_success=42)=6 FROM project_sources)
                AND (SELECT NOT enabled FROM news_channels WHERE id='project-2') AS "Value"
            """).SingleAsync(Token));
        var after = await store.News.SelectNewsAsync(symbol, Token, id);
        Assert.True(after.Generation > before.Generation);
        Assert.Contains(after.Channels, item => item.Id == channel && item.Asset == asset);
        Assert.DoesNotContain(after.Channels, item => item.Id is "project-2" or "source-80" or "source-244");
        Assert.DoesNotContain(after.Channels, item => item.Category == "project" && item.Asset != asset);
        await db.Database.ExecuteSqlAsync($"""
            UPDATE project_sources SET asset='coin:1' WHERE channel_id={channel}
            """, Token);
        var mismatched = await store.News.SelectNewsAsync(symbol, Token, id);
        Assert.DoesNotContain(mismatched.Channels, item => item.Id == channel);
    }

    [Fact]
    public async Task UnknownInstrumentReferenceRollsBackTheWholeImport()
    {
        await using var db = new ResearchDb(OwnerConnection);
        var path = Fixture.Files()["coins"];
        var coins = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path, Token))!;
        coins["rows"]![0]!["instrument"]!["market"] = "spot";
        await File.WriteAllTextAsync(path, coins.ToJsonString(), Token);

        await Assert.ThrowsAsync<InvalidDataException>(() => ApplyAsync(db));
        Assert.True(await db.Database.SqlQueryRaw<bool>("""
            SELECT NOT EXISTS (SELECT FROM instruments) AND NOT EXISTS (SELECT FROM coins)
                AND NOT EXISTS (SELECT FROM project_sources) AND NOT EXISTS (SELECT FROM init_state)
                AND NOT EXISTS (SELECT FROM init_values) AS "Value"
            """).SingleAsync(Token));
    }

    [Theory]
    [InlineData("manual")]
    [InlineData("proof")]
    [InlineData("channel")]
    [InlineData("missing")]
    public async Task ConflictingSeedBindingRollsBackWithoutOverwritingManualChanges(string scenario)
    {
        await using var db = new ResearchDb(OwnerConnection);
        await ApplyAsync(db);
        await ConfigureChannelsAsync(db);
        await db.Database.ExecuteSqlRawAsync(scenario switch
        {
            "manual" => "UPDATE project_sources SET asset='other' WHERE channel_id='project-1'",
            "proof" => "UPDATE project_sources SET proof='other' WHERE channel_id='project-1'",
            "channel" => "UPDATE project_sources SET channel_id='project-5' WHERE channel_id='project-1'",
            "missing" => "DELETE FROM init_values WHERE table_name='project_sources' AND payload->>'channel_id'='project-1'",
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        }, Token);
        var file = Fixture.Files()["project_sources"];
        var seed = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(file, Token))!;
        var link = seed["rows"]!.AsArray().Single(row => row!["channel_id"]!.GetValue<string>() == "project-1")!;
        link["asset"] = "coin:1";
        await File.WriteAllTextAsync(file, seed.ToJsonString(), Token);
        const string snapshot = """
            SELECT jsonb_build_array(
                (SELECT jsonb_agg(s ORDER BY symbol,url) FROM project_sources s),
                (SELECT jsonb_agg(v ORDER BY table_name,row_key) FROM init_values v),
                (SELECT jsonb_agg(c ORDER BY id) FROM news_channels c),
                (SELECT generation FROM news_directory))::text AS "Value"
            """;
        var before = await db.Database.SqlQueryRaw<string>(snapshot).SingleAsync(Token);
        await Assert.ThrowsAsync<InvalidDataException>(() => ApplyAsync(db));
        Assert.Equal(before, await db.Database.SqlQueryRaw<string>(snapshot).SingleAsync(Token));
    }
}
