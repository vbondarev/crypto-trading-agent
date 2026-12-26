using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Simulator.Application.Storage.News;
using Simulator.Application.Storage.CandleHistory;
using Simulator.Application.Storage.Repositories;
using Simulator.Application.Studies;
using Simulator.Contracts.Studies;
using Simulator.Persistence.Database;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed class CacheMetadataTests : TestDatabase
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FingerprintsMatchStoredUtf8AndFirstWriterWins()
    {
        var store = Stores();
        const string symbol = "SOLUSDT";
        var conditions = new Conditions(symbol, "LONG", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1),
            50, 500, 5, 50, 10, 10, 20);
        var run = (await store.Research.Create("input", JsonSerializer.SerializeToElement(1), conditions,
            _ => Task.FromResult("v"), token: Token)).Run!;
        var minute = new Minute(symbol, 0, 60000, 60000, 1, 2, 1, 1, 0, "тест🌐");
        var hour = minute with { Closed = MarketInput.Hour, Available = MarketInput.Hour, Source = MarketInput.HourSource };
        Assert.Empty(await store.Market.Fingerprints(run.Id, symbol, Token));
        await store.Market.PinHours(run.Id, symbol, 42, [hour], Token);
        await store.Market.PinHours(run.Id, symbol, -1, [minute], Token);
        var other = Stores();
        var pages = await Task.WhenAll(store.Market.PinHours(run.Id, symbol, 7, [hour], Token),
            other.Market.PinHours(run.Id, symbol, 7, [minute], Token));
        Assert.Equal(pages[0], pages[1]);
        Assert.Equal(hour, Assert.Single(await store.Market.PinHours(run.Id, symbol, 42, [], Token)));
        Assert.Empty(await store.Market.Fingerprints(run.Id, "BTCUSDT", Token));
        await using var db = new ResearchDb(Connection);
        var expected = await db.Database.SqlQuery<MarketPageStamp>($"""
            SELECT edge_at AS "Edge", sha256(convert_to(input_body,'UTF8')) AS "Digest",
                   octet_length(input_body) AS "Bytes" FROM market_inputs WHERE run_id={Guid.Parse(run.Id)} ORDER BY edge_at
            """).ToListAsync(Token);
        var actual = await store.Market.Fingerprints(run.Id, symbol, Token);
        Assert.Equal(new long[] { -1, 7, 42 }, actual.Select(s => s.Edge));
        Assert.Equal(expected.Count, actual.Count);
        foreach (var (old, stamp) in expected.Zip(actual))
        {
            Assert.Equal(old.Edge, stamp.Edge);
            Assert.Equal(old.Bytes, stamp.Bytes);
            Assert.Equal(old.Digest, stamp.Digest);
        }
        foreach (var (size, digest) in new[] { (0, actual[0].Digest), (actual[0].Bytes, new byte[31]), (actual[0].Bytes, new byte[32]) })
        {
            var page = await db.MarketInputs.AsNoTracking().SingleAsync(p => p.EdgeAt == -1, Token);
            page.EdgeAt = 19;
            page.InputBytes = size;
            page.InputDigest = digest;
            db.MarketInputs.Add(page);
            await RejectedAsync(db, "market_inputs_metadata");
        }
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.Market.Fingerprints(run.Id, symbol, cancel.Token));
    }

    [Fact]
    public async Task CompositeBytesMatchPostgresForEscapingUnicodeAndNumericExtremes()
    {
        await using var db = new ResearchDb(Connection);
        var revision = Guid.NewGuid();
        var values = Enumerable.Range(1, 127).Select(i => $"a{(char)i}b")
            .Concat(["", " ", "🌐", "дерево", "\u00a0", "\u2003", "a,()\"\\\r\n", "a\u0301"]).ToArray();
        for (var i = 0; i < values.Length; i++)
        {
            var text = values[i];
            var claim = new NewsDay.Claim(text, text, text, text, text, text, long.MinValue + i, long.MaxValue - i,
                i % 2 == 0 ? null : text, i % 3 == 0);
            db.PublicationVersions.Add(new() { Id = text, Body = "a", BodyBytes = 1 });
            db.NewsFacts.Add(new()
            {
                Revision = revision, Id = text, PublicationId = text, Author = text, Action = text, Scope = text, Phase = text,
                PhaseAt = claim.At, Available = claim.Available, Supersedes = claim.Supersedes, Withdrawn = claim.Withdrawn,
                FactBytes = NewsFactSize.Bytes(claim),
            });
        }
        await db.SaveChangesAsync(Token);
        var sizes = await db.Database.SqlQuery<long>($"""
            SELECT (fact_bytes - octet_length(ROW(revision,id,publication_id,phase_at,available,author,action,scope,
                phase,supersedes,withdrawn)::text))::bigint AS "Value" FROM news_facts WHERE revision={revision}
            """).ToListAsync(Token);
        Assert.Equal(values.Length, sizes.Count);
        Assert.All(sizes, delta => Assert.Equal(0, delta));
    }

    private static async Task RejectedAsync(ResearchDb db, string constraint)
    {
        var failure = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Token));
        var error = Assert.IsType<Npgsql.PostgresException>(failure.InnerException);
        Assert.Equal(Npgsql.PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Equal(constraint, error.ConstraintName);
        db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task ApplicationCannotUnderstateNewsMetadataAndFailedPageRollsBack()
    {
        await using var db = new ResearchDb(Connection);
        var store = Stores();
        var selection = await store.News.SelectNewsAsync("ETHUSDT", Token);
        var revision = selection.Channels.Single(c => c.Id == "Fed").Revision;
        db.PublicationVersions.Add(new() { Id = "fake", Body = "🌐", BodyBytes = 1 });
        await RejectedAsync(db, "publication_versions_metadata");
        db.NewsIntervals.Add(new() { Revision = revision, ToMs = 1, Reason = "Я", ReasonBytes = 1 });
        await RejectedAsync(db, "news_intervals_metadata");
        var data = Sample(2, 100);
        var broken = data with { Coverage = [data.Coverage[0] with { Pages = -1 }] };
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            store.Archive.RecordDayAsync(revision, selection.Generation, broken, Token));
        Assert.False(await db.NewsEpochs.AnyAsync(Token));
        Assert.False(await db.PublicationVersions.AnyAsync(Token));
        Assert.NotNull(await store.Archive.RecordDayAsync(revision, selection.Generation, data, Token));
        var fact = await db.NewsFacts.AsNoTracking().FirstAsync(Token);
        fact.Id = "fake";
        fact.FactBytes = 0;
        db.NewsFacts.Add(fact);
        await RejectedAsync(db, "news_facts_metadata");
    }

    private static NewsDay Sample(int count, long offset)
    {
        var bodies = Enumerable.Range(0, count).Select(i =>
        {
            var item = new Publication("Fed", $"https://example.org/{offset}/{i}", "Равные", new string('Я', 640), "Fed", offset);
            var id = ResearchProtocol.Hash(JsonSerializer.Serialize(item, ResearchProtocol.Json));
            return new Publication.Revision(id, item, offset + 1, offset + 1, "test");
        }).ToArray();
        return new([.. bodies, bodies[0] with { Observed = offset + 2, Available = offset + 2 }],
            [.. bodies.Select((v, i) => new NewsDay.Claim(v.Id, v.Id, "a,b", "a \"b\" (x)\\", "тест🌐", "",
                offset, offset + 1, i % 2 == 0 ? null : "x\t\n", i % 2 == 0))],
            [new(offset - 1, offset + 3, offset + 4, offset + 5, false, "нет 🌐", 1, count)]);
    }

    // Независимая формула d3fcc0a. Состав старой строки факта фиксирован.
    private static Task<long> OriginalAsync(ResearchDb db, Guid revision, long day, long end) =>
        db.Database.SqlQuery<long>($"""
            SELECT (4096 + coalesce((
                SELECT sum(2048::bigint + 6::bigint * octet_length(p.body))
                FROM publication_versions p JOIN (
                    SELECT DISTINCT publication_id FROM news_evidence WHERE revision={revision} AND
                    ((phase_at>={day} AND phase_at<{end}) OR (available>={day} AND available<{end}))) e ON p.id=e.publication_id
            ),0) + coalesce((
                SELECT sum(1024::bigint + 4::bigint * octet_length(ROW(f.revision,f.id,f.publication_id,f.phase_at,
                    f.available,f.author,f.action,f.scope,f.phase,f.supersedes,f.withdrawn)::text))
                FROM news_facts f WHERE revision={revision} AND
                    ((phase_at>={day} AND phase_at<{end}) OR (available>={day} AND available<{end}))
            ),0) + coalesce((
                SELECT sum(512::bigint + 4::bigint * octet_length(i.reason))
                FROM news_intervals i WHERE revision={revision} AND from_ms<{end} AND to_ms>{day}
            ),0))::bigint AS "Value"
            """).SingleAsync(Token);

    [Fact]
    public async Task ReserveExactlyOnceBeforeReadingBodiesAcrossDayBoundaries()
    {
        var store = Stores();
        var selection = await store.News.SelectNewsAsync("ETHUSDT", Token);
        var revision = selection.Channels.Single(c => c.Id == "Fed").Revision;
        var commands = new List<string>();
        var options = new DbContextOptionsBuilder<ResearchDb>().UseNpgsql(Connection)
            .LogTo((id, _) => id == RelationalEventId.CommandExecuted, e =>
                commands.Add(((CommandExecutedEventData)e).Command.CommandText)).Options;
        await using var db = new ResearchDb(options);
        var archive = new PublicNewsStore(db);
        const long width = NewsDay.Width;
        var epoch = 0L;
        foreach (var day in new[] { -width, 0L, width, 2 * width, 3 * width })
        {
            if (day == 0)
            {
                var data = Sample(2, width - 1);
                epoch = (await archive.RecordDayAsync(revision, selection.Generation, data, Token))!.Value;
                Assert.Equal(epoch, await archive.RecordDayAsync(revision, selection.Generation, data, Token));
            }
            var expected = await OriginalAsync(db, revision, day, day + width);
            string? cached = null;
            foreach (var limit in new[] { expected, expected - 1 })
            {
                commands.Clear();
                var direct = false;
                var reads = 0;
                var result = await archive.ReadDayAsync(revision, epoch, day, bytes =>
                {
                    reads++;
                    Assert.Equal(expected, bytes);
                    var sql = Assert.Single(commands);
                    Assert.Contains("GROUP BY", sql);
                    Assert.Contains("UNION ALL", sql);
                    Assert.DoesNotContain("octet_length", sql);
                    Assert.DoesNotMatch(@"\.(body|reason|action|author|scope|phase|supersedes)\b", sql);
                    return bytes <= limit;
                }, _ =>
                {
                    Assert.Null(db.Database.CurrentTransaction);
                    Assert.Equal(System.Data.ConnectionState.Closed, db.Database.GetDbConnection().State);
                    direct = true;
                    return Task.CompletedTask;
                }, Token);
                Assert.NotNull(result);
                Assert.Equal(1, reads);
                Assert.Equal(limit < expected, direct);
                var json = JsonSerializer.Serialize(result);
                if (direct)
                {
                    Assert.Equal(cached, json);
                }
                else
                {
                    cached = json;
                }
                Assert.Equal(day is 0 or width ? 2 : 0, result.Versions.Length);
            }
        }
    }
}
