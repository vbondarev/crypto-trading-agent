using Microsoft.EntityFrameworkCore;
using Npgsql;
using Simulator.Application.Storage;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed class NewsDirectoryTests : TestDatabase
{
    [Fact]
    public async Task UpgradePreservesLegacyProofsIncludingAmbiguousPublisherAndSharedUrl()
    {
        var token = TestContext.Current.CancellationToken;
        var target = IsolatedConnection();
        await using var db = new ResearchDb(target);
        try
        {
            await db.Database.MigrateAsync("20261222134545_NewsArchive", token);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO project_sources(symbol,asset,url,host,format,proof,status,last_success)
                SELECT 'TESTUSDT',asset,url,host,format,proof,status,27 FROM project_sources
                WHERE host='blog.ethereum.org';
                INSERT INTO project_sources(symbol,asset,url,host,format,proof,status,last_success)
                VALUES ('OTHERUSDT','another:eth','https://blog.ethereum.org/en/feed.xml',
                    'blog.ethereum.org','rss','other','verified',18),
                    ('NEXTUSDT','another:eth','https://blog.ethereum.org/en/feed.xml',
                    'blog.ethereum.org','html','another proof','verified',19)
                """, token);
            var before = await db.Set<ProjectSourceRow>().AsNoTracking().OrderBy(x => x.Symbol).ThenBy(x => x.Url).ToArrayAsync(token);
            Assert.Equal(9, before.Length);
            await DatabaseAccess.MigrateAsync(target, token);
            await DatabaseAccess.MigrateAsync(target, token);
            Assert.Equal(before, await db.Set<ProjectSourceRow>().AsNoTracking().OrderBy(x => x.Symbol).ThenBy(x => x.Url).ToArrayAsync(token));
            var links = await db.Database.SqlQueryRaw<string>("""
                SELECT s.symbol FROM project_sources s WHERE s.channel_id='source-244'
                """).ToArrayAsync(token);
            Assert.Equal(new[] { "ETHUSDT", "TESTUSDT" }, links.Order());
            var ambiguous = await db.Database.SqlQueryRaw<string>("""
                SELECT s.channel_id FROM project_sources s JOIN news_channels c ON c.id=s.channel_id
                WHERE s.asset='another:eth' AND NOT c.enabled AND c.verification='pending' AND c.format='unknown'
                """).ToArrayAsync(token);
            Assert.Equal(2, ambiguous.Length);
            Assert.Single(ambiguous.Distinct());
            Assert.Equal(29, (await db.Database.SqlQueryRaw<string>("SELECT id FROM news_publishers WHERE selected")
                .ToArrayAsync(token)).Length);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task SelectionCountsPublishersAndRetainsAllProjectProofs()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(Connection);
        var selected = await db.Database.SqlQueryRaw<string>("SELECT id FROM news_publishers WHERE selected").ToArrayAsync(token);
        var expected = "195 244 26 55 7 1 3 6 100 103 117 21 126 127 92 47 94 80 88 121 172 259 120 227 bea register eurostat bls alfred".Split(' ');
        Assert.Equal(expected.Order(), selected.Order());
        var links = await db.Database.SqlQueryRaw<string>("""
            SELECT c.id FROM project_sources s JOIN news_channels c ON s.channel_id=c.id
            WHERE c.url=s.url AND s.proof<>'' AND s.status='verified'
            """).ToArrayAsync(token);
        Assert.Equal(6, links.Length);
        Assert.Single(links, x => x == "source-244");
        var topics = await db.Database.SqlQueryRaw<string>(
            "SELECT DISTINCT topic FROM news_channels WHERE publisher='bls'").ToArrayAsync(token);
        Assert.Equal(new[] { "CPI", "employment" }, topics.Order());
        var reserve = await db.Database.SqlQueryRaw<string>("""
            SELECT p.id FROM news_publishers p JOIN news_channels c ON c.publisher=p.id
            WHERE p.reserve AND p.purpose IS NULL AND NOT c.enabled
            """).ToArrayAsync(token);
        Assert.Equal(new[] { "117", "3" }, reserve.Order());
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlRawAsync("UPDATE news_channels SET enabled=true", token));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    [Theory]
    [InlineData("http://example.org/feed")]
    [InlineData("https://localhost/feed")]
    [InlineData("https://127.0.0.1/")]
    [InlineData("https://example.org/feed?api_key=synthetic")]
    [InlineData("https://example.org:444/feed")]
    public async Task MalformedChannelIsRejectedBeforeSelection(string url)
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        await db.Database.ExecuteSqlAsync($"UPDATE news_channels SET url={url} WHERE id='Fed'", token);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE news_channels SET enabled=true,automatic=true,verification='verified',proof='synthetic',checked_at=now()
            WHERE id='Fed'
            """, token);
        Assert.DoesNotContain((await new ResearchStore(Connection).SelectNewsAsync("ETHUSDT", token)).Channels,
            x => x.Id == "Fed");
    }

    [Fact]
    public async Task SevenNewChannelsSurviveRestartAndRejectInvalidPageSettings()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO news_channels(id,publisher,format,url,topic,enabled,automatic,verification,proof,checked_at)
            SELECT 'fixture-'||n,'120','rss','https://example.org/feed/'||n,'topic-'||n,true,true,'verified','test',now()
            FROM generate_series(1,7) n;
            UPDATE news_channels SET parameters=jsonb_build_object('pageSize',0) WHERE id='Bybit';
            UPDATE news_channels SET automatic=true,verification='verified',checked_at=now(),proof='test' WHERE id='Bybit';
            """, token);
        var before = await new ResearchStore(Connection).SelectNewsAsync("ATOMUSDT", token);
        Assert.Equal(7, before.Channels.Count(x => x.Id.StartsWith("fixture-", StringComparison.Ordinal)));
        Assert.DoesNotContain(before.Channels, x => x.Id == "Bybit");
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE news_channels SET parameters=jsonb_build_object('pageSize',10) WHERE id='Bybit';
            UPDATE news_channels SET automatic=true,verification='verified',checked_at=now(),proof='test' WHERE id='Bybit';
            UPDATE news_channels SET enabled=false WHERE id='fixture-2';
            """, token);
        var after = await new ResearchStore(Connection).SelectNewsAsync("ATOMUSDT", token);
        Assert.Contains(after.Channels, x => x.Id == "Bybit");
        Assert.DoesNotContain(after.Channels, x => x.Id == "fixture-2");
        Assert.True(after.Generation > before.Generation);
    }

    [Fact]
    public async Task ChangingAddressRevokesVerificationEvenWhenEnableFlagIsSet()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        var store = new ResearchStore(Connection);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE news_channels SET automatic=true,verification='verified',proof='synthetic',checked_at=now()
            WHERE id IN ('source-244','Fed','OKX')
            """, token);
        var eth = await store.SelectNewsAsync("ETHUSDT", token);
        Assert.Contains(eth.Channels, x => x.Asset == "ethereum:eth" && x.Publisher == "244");
        var atom = await store.SelectNewsAsync("ATOMUSDT", token);
        Assert.DoesNotContain(atom.Channels, x => x.Publisher == "244");
        Assert.Contains(atom.Channels, x => x.Id == "Fed" && x.Asset == null);
        Assert.Contains(atom.Channels, x => x.Id == "OKX" && x.Asset == null);
        await db.Database.ExecuteSqlRawAsync("UPDATE news_channels SET enabled=false WHERE id='Fed'", token);
        await DatabaseAccess.MigrateAsync(OwnerConnection, token);
        var after = await new ResearchStore(Connection).SelectNewsAsync("ATOMUSDT", token);
        Assert.Equal(atom.Storage, after.Storage);
        Assert.True(after.Generation > atom.Generation);
        Assert.DoesNotContain(after.Channels, x => x.Id == "Fed");
        await db.Database.ExecuteSqlRawAsync("UPDATE news_channels SET enabled=true WHERE id='Fed'", token);
        Assert.Contains((await store.SelectNewsAsync("ATOMUSDT", token)).Channels, x => x.Id == "Fed");
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE news_channels SET url='https://example.invalid/other',enabled=true,verification='verified'
            WHERE id='Fed'
            """, token);
        Assert.DoesNotContain((await store.SelectNewsAsync("ETHUSDT", token)).Channels, x => x.Id == "Fed");
    }
}
