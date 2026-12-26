using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Simulator.Contracts.Studies;
using Simulator.Persistence.Database;
using Simulator.Persistence.Entities;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed class ModelReadingTests : TestDatabase
{
    [Fact]
    public async Task EveryTableMaterializesWithItsPermittedRole()
    {
        var token = TestContext.Current.CancellationToken;
        await using var owner = new ResearchDb(OwnerConnection);
        await using var app = new ResearchDb(Connection);
        app.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        var start = DateTimeOffset.UnixEpoch;
        var conditions = new Conditions("BTCUSDT", "LONG", start, start.AddMinutes(1), 50, 500, 5, 50, 10, 10, 20);
        var run = (await Stores().Research.Create("catalog", JsonSerializer.SerializeToElement(conditions),
            conditions, _ => Task.FromResult("v"), token: token)).Run!;
        var id = Guid.Parse(run.Id);
        var instrument = (await app.Instruments.SingleAsync(x => x.Symbol == "BTCUSDT", token)).Id;
        var directory = await app.NewsDirectory.SingleAsync(token);
        var channel = await app.NewsChannels.SingleAsync(x => x.Id == "test-a", token);
        var revision = channel.Revision;
        Assert.NotEqual(Guid.Empty, revision);
        Assert.Equal(JsonValueKind.Object, JsonSerializer.Deserialize<JsonElement>(channel.Parameters).ValueKind);
        Assert.NotEmpty(await app.NewsPublishers.ToArrayAsync(token));
        Assert.True((await app.InitState.SingleAsync(token)).Ready);
        Assert.NotEmpty(await owner.InitValues.AsNoTracking().ToArrayAsync(token));
        var coin = await app.Coins.SingleAsync(x => x.Id == 4, token);
        Assert.Null(coin.InstrumentId);
        Assert.Equal("Contract-AbC", JsonSerializer.Deserialize<JsonElement>(coin.Network).GetProperty("test-net").GetString());

        owner.Add(new ProjectSourceRow("BTCUSDT", "coin:1", "https://example.org/no-channel", "example.org",
            "html", "fixture", "verified", null));
        await owner.SaveChangesAsync(token);
        var sources = await app.ProjectSources.ToArrayAsync(token);
        Assert.Contains(sources, x => x.ChannelId == "project-1");
        Assert.Contains(sources, x => x.ChannelId == null && x.LastSuccess == null);

        await SupplyChannelAsync(owner, "test-a", row => row["topic"] = "another", token);
        await SupplyChannelAsync(owner, "test-a", row => row["enabled"] = false, token);
        var versions = await owner.NewsChannelHistory.Where(x => x.Id == "test-a").ToArrayAsync(token);
        Assert.Equal(2, versions.Select(x => x.Revision).Distinct().Count());
        Assert.Contains(versions, x => x.Revision == revision);
        Assert.Contains(versions, x => x.Topic == "another" && x.Proof == null && x.CheckedAt == null);
        Assert.All(versions, x => Assert.Equal(DateTimeKind.Utc, x.ArchivedAt.Kind));
        Assert.True(await app.NewsChannels.AnyAsync(x => x.Id == "test-a" && !x.Enabled, token));
        var updated = await app.NewsDirectory.SingleAsync(token);
        Assert.Equal(directory.StorageId, updated.StorageId);
        Assert.True(updated.Generation > directory.Generation);

        // Доказательства относятся к прежней версии канала и продолжают читаться.
        await app.Database.ExecuteSqlAsync($"""
            INSERT INTO news_requests VALUES ({id},'request');
            INSERT INTO coverage_scans VALUES ('fixture',3,1,1,1);
            INSERT INTO event_versions VALUES ('event','body');
            INSERT INTO publication_versions(id,body,body_bytes) VALUES ('item','body',4);
            INSERT INTO publication_observations VALUES ('item',2);
            INSERT INTO news_evidence VALUES ({revision},'item',2,2,1);
            INSERT INTO news_facts(revision,id,publication_id,phase_at,available,author,action,scope,phase,supersedes,withdrawn,fact_bytes)
            SELECT v.*,octet_length(v::text) FROM (VALUES ({revision},'fact','item',1,2,'author','action','scope','phase',NULL,false))
            AS v(revision,id,publication_id,phase_at,available,author,action,scope,phase,supersedes,withdrawn);
            INSERT INTO news_intervals(revision,from_ms,to_ms,observed,expires,complete,reason,pages,items,reason_bytes)
            SELECT v.*,octet_length(v.reason) FROM (VALUES ({revision},0,3,2,4,true,'ok',1,1))
            AS v(revision,from_ms,to_ms,observed,expires,complete,reason,pages,items);
            INSERT INTO candle_leases VALUES (gen_random_uuid(),{instrument},1,0,60000,now());
            INSERT INTO candle_versions (instrument_id,opened_at,closed_at,available_at,open,high,low,close,source)
                VALUES ({instrument},0,60000,61000,1,2,1,1,'fixture');
            INSERT INTO history_pages VALUES ({id},'filter','','page',NULL,now());
            INSERT INTO history_ranges VALUES ({id},{instrument},0,60000,1,'digest');
            INSERT INTO market_inputs(run_id,instrument_id,edge_at,input_body,input_bytes,input_digest)
            VALUES ({id},{instrument},0,'input',5,sha256(convert_to('input','UTF8')));
            INSERT INTO market_results VALUES ({id},'digest','calculation',now(),NULL,NULL);
            INSERT INTO research_news VALUES ({id},'sources','evidence','report','digest');
            """, token);
        Assert.Equal("request", (await app.NewsRequests.SingleAsync(token)).Snapshot);
        // Прямые вставки фикстуры больше не ведут счётчик.
        Assert.False(await app.NewsEpochs.AnyAsync(x => x.Revision == revision, token));
        app.NewsEpochs.Add(new() { Revision = revision, Generation = 3 });
        await app.SaveChangesAsync(token);
        app.ChangeTracker.Clear();
        Assert.Equal(3, (await app.NewsEpochs.SingleAsync(x => x.Revision == revision, token)).Generation);
        Assert.Equal(revision, (await app.NewsEvidence.SingleAsync(token)).Revision);
        Assert.Null((await app.NewsFacts.SingleAsync(token)).Supersedes);
        Assert.True((await app.NewsIntervals.SingleAsync(token)).Complete);
        await app.Accounts.SingleAsync(token);
        await app.ResearchRuns.SingleAsync(token);
        await app.ResearchParameters.SingleAsync(token);
        await app.ResearchChanges.SingleAsync(token);
        await app.CoverageScans.SingleAsync(token);
        await app.EventVersions.SingleAsync(token);
        await app.PublicationVersions.SingleAsync(token);
        await app.PublicationObservations.SingleAsync(token);
        await app.CandleLeases.SingleAsync(token);
        await app.CandleVersions.SingleAsync(token);
        await app.HistoryPages.SingleAsync(token);
        await app.HistoryRanges.SingleAsync(token);
        await app.MarketInputs.SingleAsync(token);
        await app.MarketResults.SingleAsync(token);
        await app.ResearchNews.SingleAsync(token);
    }

    [Fact]
    public async Task DeferredCoinLinkIsCheckedAtCommit()
    {
        var token = TestContext.Current.CancellationToken;
        await using var owner = new ResearchDb(OwnerConnection);
        await using var tx = await owner.Database.BeginTransactionAsync(token);
        var coin = new CoinRow { Symbol = "TST", Name = "Synthetic", InstrumentId = long.MaxValue };
        owner.Add(coin);
        await owner.SaveChangesAsync(token);
        Assert.Equal(101, coin.Id);
        Assert.Equal("{}", coin.Network);
        var exception = await Assert.ThrowsAsync<PostgresException>(() => tx.CommitAsync(token));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, exception.SqlState);
        Assert.Equal("coins_instrument_id_fkey", exception.ConstraintName);
    }
}
