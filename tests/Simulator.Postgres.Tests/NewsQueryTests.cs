using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Simulator.Application.Storage.News;
using Simulator.Application.Studies;
using Simulator.Contracts.Studies;
using Simulator.Persistence.Database;
using Simulator.Persistence.Entities;
using Simulator.Persistence.Seeding;
using Xunit;
using static Simulator.Contracts.Studies.ResearchProtocol;

namespace Simulator.Postgres.Tests;

public sealed class NewsQueryTests : TestDatabase
{
    [Fact]
    public async Task DirectoryPreservesUnlinkedChannelsAndComparesOnlyThirdUrlSegment()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(Connection);
        await using var owner = new ResearchDb(OwnerConnection);
        var original = await NewsDirectoryQuery.ReadAsync(db, "ATOMUSDT", null, token);
        var ids = original.Entries.Select(e => e.Id).ToArray();
        Assert.Equal(40, ids.Length);
        Assert.Equal(0, original.Entries.Single(e => e.Id == "project-1").Epoch);
        foreach (var (url, host, linked) in new[]
        {
            ("https://EXAMPLE.org:8080/a", "example.ORG:8080", true),
            ("https://example.org:8080/a", "example.org", false),
            ("x//[ABCD::1]:42", "[abcd::1]:42", true),
            ("https://ДОМЕН.РФ/a", "домен.рф", true),
            ("https://İ.Σ/é", "i.σ", true),
            ("https://Σ/", "ς", false),
            ("https://É/", "é", false),
            ("https://host?x=1", "host", false),
            ("bad/url", "url", false),
            ("///host", "host", false),
            ("bad/url/HOST/a", "host", true),
        })
        {
            await owner.Database.ExecuteSqlAsync($"""
                UPDATE news_channels SET url={url} WHERE id='project-1';
                UPDATE project_sources SET url={url},host={host} WHERE channel_id='project-1'
                """, token);
            var result = await NewsDirectoryQuery.ReadAsync(db, "ATOMUSDT", null, token);
            Assert.Equal(ids, result.Entries.Select(e => e.Id));
            var entry = result.Entries.Single(e => e.Id == "project-1");
            Assert.Equal(url, entry.Url);
            Assert.Equal(linked ? "coin:3" : null, entry.Asset);
            Assert.Equal(linked ? "verified" : null, entry.LinkStatus);
            Assert.Equal(linked ? "synthetic proof" : null, entry.LinkProof);
            Assert.Equal("{}", entry.Parameters);
        }
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task NewsDaysClipBeforeRoundingAndMergeOnlyTheRequestedRevision()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(Connection);
        var store = new PublicNewsStore(db);
        var revision = Guid.NewGuid();
        var other = Guid.NewGuid();
        const long day = NewsDay.Width, start = day + 1, end = 7 * day + 1;
        Assert.Empty(await store.NewsDaysAsync(revision, start, end, token));
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO publication_versions(id,body,body_bytes) VALUES ('item','body',4);
            INSERT INTO news_evidence VALUES
                ({revision},'item',1,{5 * day},{2 * day}),
                ({revision},'item',2,{end},{day}),
                ({other},'item',1,{4 * day},{4 * day});
            INSERT INTO news_facts(revision,id,publication_id,phase_at,available,author,action,scope,phase,supersedes,withdrawn,fact_bytes)
            SELECT v.*,octet_length(v::text) FROM (VALUES
                ({revision},'a','item',{3 * day},{6 * day},'a','b','c','d',NULL,false),
                ({revision},'b','item',{2 * day},{5 * day},'a','b','c','d',NULL,false),
                ({other},'a','item',{4 * day},{4 * day},'a','b','c','d',NULL,false))
            AS v(revision,id,publication_id,phase_at,available,author,action,scope,phase,supersedes,withdrawn);
            INSERT INTO news_intervals(revision,from_ms,to_ms,observed,expires,complete,reason,pages,items,reason_bytes)
            SELECT v.*,octet_length(v.reason) FROM (VALUES
                ({revision},0,{start},1,2,true,'before',1,1),
                ({revision},{end},{end + 1},1,2,true,'after',1,1),
                ({other},{4 * day},{5 * day},1,2,true,'other',1,1))
            AS v(revision,from_ms,to_ms,observed,expires,complete,reason,pages,items);
            """, token);
        Assert.Equal(new long[] { 2 * day, 3 * day, 5 * day, 6 * day }, await store.NewsDaysAsync(revision, start, end, token));
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO news_intervals(revision,from_ms,to_ms,observed,expires,complete,reason,pages,items,reason_bytes)
            SELECT v.*,octet_length(v.reason) FROM (VALUES
                ({revision},0,{5 * day},1,2,true,'crossing',1,1),
                ({revision},{end - 1},{end + 1},1,2,true,'last',1,1)
            ) AS v(revision,from_ms,to_ms,observed,expires,complete,reason,pages,items)
            """, token);
        Assert.Equal(new long[] { day, 2 * day, 3 * day, 5 * day, 6 * day, 7 * day }, await store.NewsDaysAsync(revision, start, end, token));
        Assert.Equal(new long[] { 4 * day }, await store.NewsDaysAsync(other, start, end, token));
        Assert.Empty(await store.NewsDaysAsync(revision, start, start, token));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.NewsDaysAsync(revision, start, end, cancelled.Token));
    }

    [Fact]
    public async Task AdmissionDistinguishesUnavailableFromUnobserved()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(Connection);
        await using var owner = new ResearchDb(OwnerConnection);
        Assert.True(await DatabaseAccess.DirectoryReadyAsync(db, token));
        var store = new PublicNewsStore(db);
        Task<Guid> Revision() => db.NewsChannels.Where(c => c.Id == "test-a").Select(c => c.Revision).SingleAsync(token);
        var revision = await Revision();
        Task<long> Generation() => db.NewsDirectory.Select(d => d.Generation).SingleAsync(token);
        Assert.Null(await store.NewsEpochAsync(revision, await Generation(), token));
        await owner.Database.ExecuteSqlRawAsync("UPDATE news_channels SET verification='trial' WHERE id='test-a'", token);
        revision = await Revision();
        var current = await Generation();
        Assert.Equal(0L, await store.NewsEpochAsync(revision, current, token));
        Assert.Null(await store.NewsEpochAsync(revision, current + 1, token));
        Assert.Null(await store.NewsEpochAsync(revision, 0, token));
        var empty = new NewsDay([], [], []);
        Assert.Null(await store.RecordDayAsync(revision, current + 1, empty, token));
        // SingleOrDefault для отсутствующего поколения возвращает ноль.
        Assert.Equal(0L, await store.RecordDayAsync(revision, 0, empty, token));
        await owner.Database.ExecuteSqlRawAsync("UPDATE news_channels SET enabled=false WHERE id='test-a'", token);
        revision = await Revision();
        Assert.Null(await store.RecordDayAsync(revision, await Generation(), empty, token));
        Assert.Null(await store.NewsEpochAsync(revision, await Generation(), token));
    }

    [Fact]
    public async Task ProjectLinksRequireExactAssetAndMatchingRunInstrument()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(Connection);
        var start = DateTimeOffset.UnixEpoch;
        var conditions = new Conditions("ETHUSDT", "LONG", start, start.AddMinutes(1), 50, 500, 5, 50, 10, 10, 20);
        var run = (await Stores().Research.Create("binding", JsonSerializer.SerializeToElement(conditions),
            conditions, _ => Task.FromResult("v"), token: token)).Run!;
        var id = Guid.Parse(run.Id);
        async Task<string[]> Assets(string symbol, Guid? runId) =>
            (await NewsDirectoryQuery.ReadAsync(db, symbol, runId, token)).Entries.Select(x => x.Asset).OfType<string>().Distinct().ToArray();
        Assert.Equal(["coin:2"], await Assets("ETHUSDT", id));
        Assert.Equal(["coin:3"], await Assets("ATOMUSDT", null));
        Assert.Empty(await Assets("ATOMUSDT", id));
        Assert.Empty(await Assets("ETHUSDT", Guid.Empty));
        Assert.Empty(await Assets("UNKNOWN", null));

        await using var owner = new ResearchDb(OwnerConnection);
        owner.Add(new ProjectSourceRow("ETHUSDT", "coin:02", "https://example.org/extra", "example.org",
            "html", "fixture", "verified", null));
        await owner.SaveChangesAsync(token);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            DirectoryInitializer.InitializeAsync(owner, Fixture.Files(), NullLogger.Instance, token));
        Assert.Equal("Unmapped project source", error.Message);
    }

    [Fact]
    public async Task DayUsesFirstObservationAcrossDaysAndStrictOverlap()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(Connection);
        var store = new PublicNewsStore(db);
        var revision = await db.NewsChannels.Where(c => c.Id == "Fed").Select(c => c.Revision).SingleAsync(token);
        const long day = NewsDay.Width, end = day * 2;
        var body = JsonSerializer.Serialize(new Publication("Fed", "https://example.org", "item", "text", "author", day), Json);
        var id = Hash(body);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO publication_versions(id,body,body_bytes) VALUES ({id},{body},{System.Text.Encoding.UTF8.GetByteCount(body)}),('old','invalid',7),('next','invalid',7);
            INSERT INTO news_evidence VALUES
                ({revision},'old',1,1,1),({revision},'old',{day},{day},{day}),
                ({revision},'next',{end},{end},{end}),({revision},{id},{end},{end},{day});
            INSERT INTO news_facts(revision,id,publication_id,phase_at,available,author,action,scope,phase,supersedes,withdrawn,fact_bytes)
            SELECT v.*,octet_length(v::text) FROM (VALUES
                ({revision},'old','old',1,1,'a','b','c','d',NULL,false),
                ({revision},'old','old',{day},{day},'a','b','c','d',NULL,false),
                ({revision},'next','next',{end},{end},'a','b','c','d',NULL,false),
                ({revision},'z',{id},1,{day},'a','b','c','d',NULL,false),
                ({revision},'a',{id},1,{day},'a','b','c','d',NULL,false),
                ({revision},'b',{id},{end-1},{end},'a','b','c','d',NULL,false))
            AS v(revision,id,publication_id,phase_at,available,author,action,scope,phase,supersedes,withdrawn);
            INSERT INTO news_intervals(revision,from_ms,to_ms,observed,expires,complete,reason,pages,items,reason_bytes)
            SELECT v.*,octet_length(v.reason) FROM (VALUES
                ({revision},0,{day},1,2,true,'before',1,1),({revision},{end},{end+1},1,2,true,'after',1,1),
                ({revision},{day},{end},2,3,true,'last',1,1),({revision},{day},{end},1,2,true,'middle',1,1),
                ({revision},0,{day+1},1,2,true,'first',1,1))
            AS v(revision,from_ms,to_ms,observed,expires,complete,reason,pages,items);
            """, token);
        var epoch = await DatabaseAccess.ReadNewsEpochAsync(db, revision, token);
        Assert.Equal(0, epoch); // Прямые вставки проверяют отбор, без участия писателя версий.
        var data = await store.ReadDayAsync(revision, epoch, day, _ => true, _ => Task.CompletedTask, token);
        Assert.NotNull(data);
        Assert.Equal(id, Assert.Single(data.Versions).Id);
        Assert.Equal(["a", "z", "b"], data.Facts.Select(x => x.Id));
        Assert.Equal(["first", "middle", "last"], data.Coverage.Select(x => x.Reason));
        Assert.Empty(db.ChangeTracker.Entries());
    }
}
