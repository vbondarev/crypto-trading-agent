using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Simulator.Application.Studies;
using Simulator.Contracts.Studies;
using Simulator.DatabaseHosting.Integrations;
using Simulator.WebApi.Integrations;
using Xunit;
using Simulator.Persistence.Database;
using Simulator.Persistence.Entities;
using Simulator.Application.Storage.News;

namespace Simulator.Postgres.Tests;

using Research = Simulator.Contracts.Studies.Research;

public sealed class NewsArchiveTests : TestDatabase
{
    private sealed class Response(string text) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text) });
    }

    [Theory]
    [InlineData("Retraction:", true, "Fed")]
    [InlineData("Correction:", false, "Fed")]
    [InlineData("Retraction:", true, "FedAll")]
    [InlineData("Correction:", false, "FedAll")]
    public async Task ExplicitReplacementAcrossUrlsChangesOnlyLaterDecisions(string prefix, bool withdrawn, string secondFeed)
    {
        var token = TestContext.Current.CancellationToken;
        var store = new TestStores(Connection);
        var options = NewsFixture.Limits;
        options.CacheEnabled = true;
        var budget = new CandleBudget();
        budget.Update(256L * 1024 * 1024, 50);
        var cache = new NewsCache(store.Archive, budget, options, token);
        const string url = "https://www.federalreserve.gov/newsevents/pressreleases/policy";
        async Task<(NewsChannel Channel, NewsDay Data)> Load(string item, string feed)
        {
            var selection = await store.News.SelectNewsAsync("ETHUSDT", token);
            using var factory = new Response($"<rss xmlns:dct='http://purl.org/dc/terms/'><channel>{item}</channel></rss>");
            var source = new NewsSource(factory, options, cache);
            await source.CollectAsync(selection, selection.Channels.Single(x => x.Id == feed), 0,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), token);
            selection = await store.News.SelectNewsAsync("ETHUSDT", token);
            var channel = selection.Channels.Single(x => x.Id == feed);
            return (channel, (await cache.RangeAsync(selection, channel, 0, long.MaxValue, token))!);
        }

        var first = await Load($"<item><title>Decision</title><link>{url}</link><pubDate>Sat, 1 Jun 2024 12:00:00 GMT</pubDate></item>", "Fed");
        var original = Assert.Single(first.Data.Versions);
        var initial = new NewsAnalysis.Fact("fact", original.Available, [original]);
        var phase = new NewsAnalysis.PhaseWindow("Сообщение", original.Available, null, null);
        var proof = NewsProof.Check(initial, phase, [first.Channel], [.. first.Data.Facts], "ETHUSDT", original.Available + 1);
        Assert.Equal(original.Id, proof.Evidence);
        var form = new Conditions("ETHUSDT", "LONG", DateTimeOffset.UnixEpoch, DateTimeOffset.UtcNow, 50, 500, 5, 50, 10, 10, 20);
        var run = (await store.Research.Create("prior", JsonSerializer.SerializeToElement(form), form, _ => Task.FromResult("v"),
            owner: "prior", profile: Guid.NewGuid(), token: token)).Run!;
        run = (await store.Research.Change(run, run with { ContextRead = true, Sequence = 2, Session = "prior", MarketDigest = "market" }, token))!;
        var saved = JsonSerializer.Serialize(initial with { Phases = [phase with { Confirmation = proof }] }, ResearchProtocol.Json);
        var pinned = (await store.News.PinNews(run, "Fed", [original.Id], [], [], saved, token))!;

        var later = await Load($"<item><title>{prefix} Decision</title><link>{url}2</link><dct:replaces>{url}</dct:replaces>" +
            "<pubDate>Sun, 2 Jun 2024 12:00:00 +0000</pubDate></item>", secondFeed);
        var change = Assert.Single(later.Data.Facts, x => x.Supersedes != null);
        Assert.Equal(withdrawn, change.Withdrawn);
        string? Check(NewsDay day, long end) => NewsProof.Check(new("fact", original.Available, [original]),
            new("Сообщение", original.Available, null, null), [first.Channel], [.. day.Facts], "ETHUSDT", end).Evidence;
        var combined = first.Data with { Facts = [.. first.Data.Facts, change] };
        Assert.Equal(original.Id, Check(combined, change.Available));
        Assert.Null(Check(combined, change.Available + 1));
        Assert.Equal(original.Id, Check(first.Data with { Facts = [.. first.Data.Facts, change with { Author = "other" }] },
            change.Available + 1));
        Assert.NotEqual(change.Supersedes, NewsProof.DocumentId(later.Channel with { Asset = "other" }, url));
        var reopened = (await new ResearchNewsStore(new(Connection)).News(run.Id, token))!;
        Assert.Equal(pinned.Digest, reopened.Digest);
        Assert.Equal(saved, reopened.Report);
        Assert.Equal(original.Id, Check(first.Data, change.Available + 1));
    }

    [Fact]
    public async Task AtomRejectsAmbiguousTimestampsAndNormalizesAnExplicitOffset()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new TestStores(Connection);
        await using var owner = new ResearchDb(OwnerConnection);
        await owner.Database.ExecuteSqlRawAsync("""
            UPDATE news_channels SET format='atom' WHERE id='Fed';
            UPDATE news_channels SET automatic=true,verification='verified',checked_at=now(),proof='test' WHERE id='Fed'
            """, token);
        const string feed = """
            <feed xmlns="http://www.w3.org/2005/Atom">
              <entry><title>Exact</title><link href="https://www.federalreserve.gov/a"/><published>2024-01-01T03:00:00+03:00</published></entry>
              <entry><title>No offset</title><link href="https://www.federalreserve.gov/b"/><published>2024-01-01T00:00:00</published></entry>
              <entry><title>Day</title><link href="https://www.federalreserve.gov/c"/><published>2024-01-01</published></entry>
            </feed>
            """;
        var selection = await store.News.SelectNewsAsync("ETHUSDT", token);
        var cache = new NewsCache(store.Archive, new CandleBudget(), NewsFixture.Limits, token);
        using var handler = new Response(feed);
        var source = new NewsSource(handler, NewsFixture.Limits, cache);
        await source.CollectAsync(selection, selection.Channels.Single(x => x.Id == "Fed"), 0,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), token);
        selection = await store.News.SelectNewsAsync("ETHUSDT", token);
        var rows = await cache.RangeAsync(selection, selection.Channels.Single(x => x.Id == "Fed"), 0, long.MaxValue, token);
        Assert.Equal(3, rows!.Versions.Length);
        Assert.Equal(1704067200000L, Assert.Single(rows.Versions, r => r.Item.Published != null).Item.Published);
        Assert.Equal("Exact", Assert.Single(rows.Facts).Action);
    }

    [Fact]
    public async Task CorrectedRegisterDocumentRetainsDatePrecisionAndPredecessor()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new TestStores(Connection);
        var selection = await store.News.SelectNewsAsync("ETHUSDT", token);
        var cache = new NewsCache(store.Archive, new CandleBudget(), NewsFixture.Limits, token);
        using var handler = new Response("""
            {"total_pages":1,"count":2,"results":[
              {"title":"Rule","html_url":"https://www.federalregister.gov/a","document_number":"A","publication_date":"2024-01-01"},
              {"title":"Correction","html_url":"https://www.federalregister.gov/b","document_number":"B","publication_date":"2024-01-02",
                "correction_of":{"document_number":"A"},"effective_on":"2024-02-01"}]}
            """);
        var source = new NewsSource(handler, NewsFixture.Limits, cache);
        await source.CollectAsync(selection, selection.Channels.Single(x => x.Id == "source-register"), 0,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), token);
        selection = await store.News.SelectNewsAsync("ETHUSDT", token);
        var channel = selection.Channels.Single(x => x.Id == "source-register");
        var versions = (await cache.RangeAsync(selection, channel, 0, long.MaxValue, token))!.Versions;
        var corrected = Assert.Single(versions, x => x.Item.Identity == "B");
        Assert.Equal(Assert.Single(versions, x => x.Item.Identity == "A").Item.Identity, corrected.Item.Record!.Replaces);
        Assert.Equal(new DateOnly(2024, 2, 1), corrected.Item.Record.Effective);
        Assert.Null(corrected.Item.Published);
        Assert.Empty(NewsAnalysis.Select([.. versions], [channel.Id], "ETHUSDT", 0, long.MaxValue, new HashSet<string> { channel.Id }));
    }

    [Fact]
    public async Task MatchVintageOnlyToTheSameMeasurementAndNeverInferReleaseTime()
    {
        var token = TestContext.Current.CancellationToken;
        var start = new DateTimeOffset(2024, 6, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var channels = (await new ResearchNewsStore(new(Connection)).SelectNewsAsync("ETHUSDT", token)).Channels;
        var employment = channels.Single(x => x.Id == "bls1-employment");
        var fred = employment with
        {
            Format = "fred", Url = "https://api.stlouisfed.org/fred/series/observations",
            Parameters = """{"series":"PAYEMS","originFor":"PAYEMS","originSeries":"CES0000000001","agency":"BLS","unit":"thousands of persons"}""",
        };
        using var first = new Response("""
            {"status":"REQUEST_SUCCEEDED","Results":{"series":[{"seriesID":"CES0000000001","data":[{"year":"2024","period":"M05","value":"100"}]}]}}
            """);
        using var next = new Response("""
            {"observations":[{"date":"2024-05-01","realtime_start":"2024-06-01","realtime_end":"2024-06-01","value":"100"},
                {"date":"2024-05-01","realtime_start":"2024-06-02","realtime_end":"2024-06-02","value":"101"}]}
            """);
        using var blsClient = first.CreateClient("news");
        using var fredClient = next.CreateClient("news");
        var end = start + 2 * NewsDay.Width;
        var bls = Assert.Single(await NewsSource.SeriesAsync(blsClient, employment, null, start, end, token));
        var data = await NewsSource.SeriesAsync(fredClient, fred, new RoleProjection { Fred = "synthetic-only" }, start, end, token);
        Publication.Revision[] rows = [new("B", bls, start, start, "test"), new("1", data[0], start, start, "test"),
            new("2", data[1], end, end, "test")];
        Assert.All(rows, row => Assert.Null(row.Item.Published));
        Assert.Equal("same-level", Assert.Single(Publication.Compare(rows, end)).State);
        Assert.Equal(new Publication.SeriesMatch("2", "B", "different-level"), Publication.Compare(rows, end + 1)[1]);
        Assert.All(Publication.Compare(rows[1..], end + 1), match => Assert.Null(match.Origin));
    }

    private sealed class ExchangeIndex(int total, bool failSecond = false) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var firstPage = request.RequestUri!.AbsoluteUri == NewsFixture.Address("Bybit");
            if (!firstPage && failSecond)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }
            var list = Enumerable.Range(1, total).Skip(firstPage ? 0 : 20).Take(20).Select(index =>
                new { url = "https://announcements.bybit.com/article" + index, title = "ATOM " + index, publishTime = 100 - index });
            var json = JsonSerializer.Serialize(new { retCode = 0, result = new { list, total } });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }

    private static async Task<string[]> CollectAsync(IHttpClientFactory factory, TestStores store, CancellationToken token)
    {
        var selected = await store.News.SelectNewsAsync("ATOMUSDT", token);
        var channel = selected.Channels.Single(x => x.Id == "Bybit");
        var cache = new NewsCache(store.Archive, new CandleBudget(), NewsFixture.Limits, token);
        var source = new NewsSource(factory, NewsFixture.Limits, cache);
        await source.CollectAsync(selected, channel, 0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), token);
        return (await store.Contexts.Revisions(long.MaxValue, token)).Select(x => x.Id).ToArray();
    }

    private async Task ApproveAsync(CancellationToken token)
    {
        await using var db = new ResearchDb(OwnerConnection);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE news_channels SET automatic=false;
            UPDATE news_channels SET automatic=true, verification='verified', checked_at=now(), proof='test'
            WHERE id='Bybit'
            """, token);
    }

    [Fact]
    public async Task FivePartialReadsCannotProveExchangeCoverage()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new TestStores(Connection);
        using var index = new ExchangeIndex(21, failSecond: true);
        await ApproveAsync(token);
        for (var i = 0; i < 5; i++)
        {
            var partial = await CollectAsync(index, store, token);
            Assert.Equal(20, partial.Length);
        }
        Assert.Equal(20, (await store.Contexts.Revisions(long.MaxValue, token)).Length);
        var selection = await store.News.SelectNewsAsync("ATOMUSDT", token);
        var cache = new NewsCache(store.Archive, new CandleBudget(), NewsFixture.Limits, token);
        var block = await cache.RangeAsync(selection, selection.Channels.Single(), 0, long.MaxValue, token);
        Assert.NotEmpty(block!.Coverage);
        Assert.DoesNotContain(block.Coverage, interval => interval.Complete);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(20)]
    [InlineData(21)]
    public async Task ConfirmedIndexBecomesEvidenceOnlyAfterCompletion(int total)
    {
        var token = TestContext.Current.CancellationToken;
        var store = new TestStores(Connection);
        using var index = new ExchangeIndex(total);
        await ApproveAsync(token);
        var result = await CollectAsync(index, store, token);
        Assert.Equal(total, result.Length);
        var restarted = new TestStores(Connection);
        var selection = await restarted.News.SelectNewsAsync("ATOMUSDT", token);
        var cache = new NewsCache(restarted.Archive, new CandleBudget(), NewsFixture.Limits, token);
        var block = await cache.RangeAsync(selection, selection.Channels.Single(), 0, long.MaxValue, token);
        var completed = Assert.Single(block!.Coverage, x => x.Complete).Observed;
        var at = await cache.RangeAsync(selection, selection.Channels.Single(), 0, completed, token);
        var after = await cache.RangeAsync(selection, selection.Channels.Single(), 0, completed + 1, token);
        Assert.DoesNotContain(at!.Coverage, x => x.Complete);
        Assert.Equal(completed, Assert.Single(after!.Coverage, x => x.Complete).Observed);
    }

    private sealed class Pages(TestStores store) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var number = request.RequestUri!.AbsoluteUri == NewsFixture.Address("Bybit") ? 1 : 2;
            if (number == 2)
            {
                var first = Assert.Single(await store.Contexts.Revisions(long.MaxValue, token));
                Assert.Equal("ATOM 1", first.Item.Title);
            }

            var list = new[] { new { url = "https://announcements.bybit.com/page" + number, title = "ATOM " + number, publishTime = 1 } };
            var json = JsonSerializer.Serialize(new { retCode = 0, result = new { list, total = 40 } });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        }
    }

    [Fact]
    public async Task CommitsEachPageBeforeReadingTheNextOne()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new TestStores(Connection);
        using var pages = new Pages(store);
        await ApproveAsync(token);
        var result = await CollectAsync(pages, store, token);
        Assert.Equal(2, result.Length);
        var selection = await store.News.SelectNewsAsync("ATOMUSDT", token);
        var cache = new NewsCache(store.Archive, new CandleBudget(), NewsFixture.Limits, token);
        var block = await cache.RangeAsync(selection, selection.Channels.Single(), 0, long.MaxValue, token);
        Assert.NotEmpty(block!.Coverage);
        Assert.DoesNotContain(block.Coverage, interval => interval.Complete);
        var rows = (await store.Contexts.Revisions(long.MaxValue, token)).OrderBy(x => x.Item.Title, StringComparer.Ordinal).ToArray();
        Assert.Equal(2, rows.Length);
        Assert.True(rows[0].Observed < rows[1].Observed);
        Assert.All(rows, row => Assert.Equal(row.Observed, row.Available));
    }

    [Fact]
    public async Task EarlierObservationMayCommitAfterTheLaterOne()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new TestStores(Connection);
        var publication = new Publication("Fed", "https://www.federalreserve.gov/a", "A", "v1", "Fed", 1);
        var id = Assert.Single(await store.Contexts.Archive([publication], 30, token));
        Assert.Empty(await store.Contexts.Revisions(30, token));
        await Task.WhenAll(store.Contexts.Archive([publication], 10, token), store.Contexts.Archive([publication], 20, token));
        var restarted = new TestStores(Connection);
        Assert.Empty(await restarted.Contexts.Revisions(10, token));
        var first = Assert.Single(await restarted.Contexts.Revisions(11, token));
        Assert.Equal(id, first.Id);
        Assert.Equal(10L, first.Available);
        Assert.Equal<long[]>([10L, 20L], (await restarted.Contexts.ObservationTimes(30, token))[id]);
        Assert.Equal<long[]>([10L, 20L, 30L], (await restarted.Contexts.ObservationTimes(31, token))[id]);
        Assert.Single(await restarted.Contexts.Revisions(31, token));
    }

    [Fact]
    public async Task CancellationAndCatalogChangesCannotReplaceAnotherOwnersPinnedEvidence()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new TestStores(Connection);
        var start = DateTimeOffset.UnixEpoch.AddDays(1);
        var form = new Conditions("ATOMUSDT", "LONG", start, start.AddDays(1), 50, 500, 5, 50, 10, 10, 20);
        async Task<Research> Create(string owner)
        {
            var run = (await store.Research.Create("same", JsonSerializer.SerializeToElement(1), form, _ => Task.FromResult("v"),
                owner: owner, profile: Guid.NewGuid(), token: token)).Run!;
            return (await store.Research.Change(run, run with
            {
                ContextRead = true, Sequence = 2, Session = owner, MarketDigest = "market", DataVersion = "1-pin",
            }, token))!;
        }

        var first = await Create("first");
        var second = await Create("second");
        var catalog = await store.Contexts.Sources(form.Symbol, token);
        var article = new Publication("Project", catalog[0].Url, "ATOM", "v1", "Cosmos", 2, form.Symbol);
        var ids = await store.Contexts.Archive([article], 5, token);
        await store.Research.Change(first, first with { Cancelling = true }, token);
        Assert.Null(await store.News.PinNews(first, "Project", ids, ["shared"], catalog, "first", token));
        Assert.Null(await store.News.PinNews(second with { Session = first.Session }, "Project", ids, ["shared"], catalog, "foreign", token));
        var pinned = Assert.IsType<PinnedNews>(await store.News.PinNews(second, "Project", ids, ["shared"], catalog, "second", token));
        Assert.Null(await store.News.News(first.Id, token));
        await using var db = new ResearchDb(OwnerConnection);
        await db.Set<ProjectSourceRow>().Where(x => x.Symbol == form.Symbol)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "disabled"), token);
        var reopened = new TestStores(Connection);
        Assert.Empty(await reopened.Contexts.Sources(form.Symbol, token));
        var retry = Assert.IsType<PinnedNews>(await reopened.News.PinNews(second, "Project", [], [], [], "replacement", token));
        Assert.Equal(pinned.Digest, retry.Digest);
        Assert.Equal("second", retry.Report);
        Assert.Equal(pinned.Evidence, retry.Evidence);
        var directory = JsonSerializer.Deserialize<JsonElement>(retry.Evidence).GetProperty("directory");
        Assert.Equal(catalog[0].Url, directory[0].GetProperty("url").GetString());
        await store.Research.Change(second, (second with { Probe = false }).Finish(ResearchStatus.MarketReady), token);
        Assert.Empty(await reopened.Research.Archive("first", token));
        Assert.Equal(second.Id, Assert.Single(await reopened.Research.Archive("second", token)).Id);
    }
}
