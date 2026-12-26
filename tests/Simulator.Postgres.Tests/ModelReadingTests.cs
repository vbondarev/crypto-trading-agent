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
        var instrument = (await app.Set<InstrumentRow>().SingleAsync(x => x.Symbol == "BTCUSDT", token)).Id;
        var directory = await app.Set<NewsDirectoryRow>().SingleAsync(token);
        var channel = await app.Set<NewsChannelRow>().SingleAsync(x => x.Id == "test-a", token);
        var revision = channel.Revision;
        Assert.NotEqual(Guid.Empty, revision);
        Assert.Equal(JsonValueKind.Object, JsonSerializer.Deserialize<JsonElement>(channel.Parameters).ValueKind);
        Assert.NotEmpty(await app.Set<NewsPublisherRow>().ToArrayAsync(token));
        Assert.True((await app.Set<InitStateRow>().SingleAsync(token)).Ready);
        Assert.NotEmpty(await owner.Set<InitValueRow>().AsNoTracking().ToArrayAsync(token));
        var coin = await app.Set<CoinRow>().SingleAsync(x => x.Id == 4, token);
        Assert.Null(coin.InstrumentId);
        Assert.Equal("Contract-AbC", JsonSerializer.Deserialize<JsonElement>(coin.Network).GetProperty("test-net").GetString());

        owner.Add(new ProjectSourceRow("BTCUSDT", "coin:1", "https://example.org/no-channel", "example.org",
            "html", "fixture", "verified", null));
        await owner.SaveChangesAsync(token);
        var sources = await app.Set<ProjectSourceRow>().ToArrayAsync(token);
        Assert.Contains(sources, x => x.ChannelId == "project-1");
        Assert.Contains(sources, x => x.ChannelId == null && x.LastSuccess == null);

        await owner.Database.ExecuteSqlRawAsync("""
            UPDATE news_channels SET topic='another' WHERE id='test-a';
            DELETE FROM news_channels WHERE id='test-a';
            """, token);
        var versions = await owner.Set<NewsChannelHistoryRow>().Where(x => x.Id == "test-a").ToArrayAsync(token);
        Assert.Equal(2, versions.Select(x => x.Revision).Distinct().Count());
        Assert.Contains(versions, x => x.Revision == revision);
        Assert.Contains(versions, x => x.Topic == "another" && x.Proof == null && x.CheckedAt == null);
        Assert.All(versions, x => Assert.Equal(DateTimeKind.Utc, x.ArchivedAt.Kind));
        Assert.False(await app.Set<NewsChannelRow>().AnyAsync(x => x.Id == "test-a", token));
        var updated = await app.Set<NewsDirectoryRow>().SingleAsync(token);
        Assert.Equal(directory.StorageId, updated.StorageId);
        Assert.True(updated.Generation > directory.Generation);

        // Доказательства относятся к удалённой версии канала и продолжают читаться.
        await app.Database.ExecuteSqlAsync($"""
            INSERT INTO news_requests VALUES ({id},'request');
            INSERT INTO coverage_scans VALUES ('fixture',3,1,1,1);
            INSERT INTO event_versions VALUES ('event','body');
            INSERT INTO publication_versions VALUES ('item','body');
            INSERT INTO publication_observations VALUES ('item',2);
            INSERT INTO news_evidence VALUES ({revision},'item',2,2,1);
            INSERT INTO news_facts VALUES ({revision},'fact','item',1,2,'author','action','scope','phase',NULL,false);
            INSERT INTO news_intervals VALUES ({revision},0,3,2,4,true,'ok',1,1);
            INSERT INTO candle_leases VALUES (gen_random_uuid(),{instrument},1,0,60000,now());
            INSERT INTO candle_versions (instrument_id,opened_at,closed_at,available_at,open,high,low,close,source)
                VALUES ({instrument},0,60000,61000,1,2,1,1,'fixture');
            INSERT INTO history_pages VALUES ({id},'filter','','page',NULL,now());
            INSERT INTO history_ranges VALUES ({id},{instrument},0,60000,1,'digest');
            INSERT INTO market_inputs VALUES ({id},{instrument},0,'input');
            INSERT INTO market_results VALUES ({id},'digest','calculation',now(),NULL,NULL);
            INSERT INTO research_news VALUES ({id},'sources','evidence','report','digest');
            """, token);
        Assert.Equal("request", (await app.Set<NewsRequestRow>().SingleAsync(token)).Snapshot);
        Assert.Equal(3, (await app.Set<NewsEpochRow>().SingleAsync(x => x.Revision == revision, token)).Generation);
        Assert.Equal(revision, (await app.Set<NewsEvidenceRow>().SingleAsync(token)).Revision);
        Assert.Null((await app.Set<NewsFactRow>().SingleAsync(token)).Supersedes);
        Assert.True((await app.Set<NewsIntervalRow>().SingleAsync(token)).Complete);
        await app.Set<AccountRow>().SingleAsync(token);
        await app.Set<RunRow>().SingleAsync(token);
        await app.Set<ParametersRow>().SingleAsync(token);
        await app.Set<ChangeRow>().SingleAsync(token);
        await app.Set<CoverageScanRow>().SingleAsync(token);
        await app.Set<EventRow>().SingleAsync(token);
        await app.Set<PublicationRow>().SingleAsync(token);
        await app.Set<PublicationObservationRow>().SingleAsync(token);
        await app.Set<CandleLease>().SingleAsync(token);
        await app.Set<CandleRow>().SingleAsync(token);
        await app.Set<PageRow>().SingleAsync(token);
        await app.Set<RangeRow>().SingleAsync(token);
        await app.Set<InputRow>().SingleAsync(token);
        await app.Set<ResultRow>().SingleAsync(token);
        await app.Set<NewsRow>().SingleAsync(token);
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
