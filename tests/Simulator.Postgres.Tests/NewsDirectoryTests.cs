using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;
using Simulator.Application.Storage.Database;
using Simulator.Application.Storage.Repositories;

namespace Simulator.Postgres.Tests;

public sealed class NewsDirectoryTests : TestDatabase
{
    [Fact]
    public async Task InitialDirectoryMatchesEverySyntheticField()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await db.Database.ExecuteSqlRawAsync("SET LOCAL TIME ZONE 'UTC'", token);
        var files = Fixture.Files();
        // Сравниваем в обе стороны со входом, не используя проекции и ключи SeedTable.
        foreach (var (table, generated) in new[]
        {
            ("instruments", "NULL::text[]"), ("coins", "NULL::text[]"), ("news_publishers", "NULL::text[]"),
            ("news_channels", "ARRAY['revision']"), ("project_sources", "ARRAY['last_success']"),
            ("news_directory", "ARRAY['storage_id','generation']"),
        })
        {
            var json = await File.ReadAllTextAsync(files[table], token);
            var supplied = table is "instruments" or "coins"
                ? "SELECT item AS data FROM jsonb_array_elements(@fixture::jsonb->'rows') item"
                : $"""
                    SELECT to_jsonb(src) - coalesce({generated},ARRAY[]::text[]) AS data
                    FROM jsonb_populate_recordset(NULL::public.{table}, @fixture::jsonb->'rows') src
                    """;
            var saved = table switch
            {
                "instruments" => "SELECT to_jsonb(i)-'id' AS data FROM public.instruments i",
                "coins" => """
                    SELECT (to_jsonb(c)-'instrument_id') || jsonb_build_object('instrument',
                        CASE WHEN i.id IS NOT NULL THEN jsonb_build_object(
                            'exchange',i.exchange,'market',i.market,'symbol',i.symbol) END) AS data
                    FROM public.coins c LEFT JOIN public.instruments i ON i.id=c.instrument_id
                    """,
                _ => $"SELECT to_jsonb(t) - coalesce({generated},ARRAY[]::text[]) AS data FROM public.{table} t",
            };
            var query = $"""
                WITH supplied AS ({supplied}), saved AS ({saved})
                SELECT NOT EXISTS (
                    (SELECT * FROM supplied EXCEPT ALL SELECT * FROM saved)
                    UNION ALL
                    (SELECT * FROM saved EXCEPT ALL SELECT * FROM supplied)
                ) AS "Value"
                """;
            Assert.True(await db.Database.SqlQueryRaw<bool>(query, new NpgsqlParameter("fixture", json)).SingleAsync(token), table);
        }
        Assert.Equal(1L, await db.Database.SqlQueryRaw<long>("""SELECT generation AS "Value" FROM news_directory""").SingleAsync(token));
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
        Assert.DoesNotContain(eth.Channels, x => x.Publisher is "244" or "80");
        Assert.Contains("издателя", eth.Exclusions["source-244"]);
        Assert.Contains("издателя", eth.Exclusions["source-80"]);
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
