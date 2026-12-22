using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Simulator.Application.Storage;
using Simulator.Application.Studies;
using Simulator.Contracts.Studies;
using Simulator.WebApi.Integrations;
using Xunit;

namespace Simulator.Postgres.Tests;

using Research = Simulator.Contracts.Studies.Research;

public sealed class NewsArchiveTests : TestDatabase
{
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

    private static async Task<string[]> CollectAsync(IHttpClientFactory factory, ResearchStore store, CancellationToken token)
    {
        var selected = await store.SelectNewsAsync("ATOMUSDT", token);
        var channel = selected.Channels.Single(x => x.Id == "Bybit");
        var cache = new NewsCache(store, new CandleBudget(), NewsFixture.Limits, token);
        var source = new NewsSource(factory, NewsFixture.Limits, cache);
        await source.CollectAsync(selected, channel, 0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), token);
        return (await store.Revisions(long.MaxValue, token)).Select(x => x.Id).ToArray();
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
        var store = new ResearchStore(Connection);
        using var index = new ExchangeIndex(21, failSecond: true);
        await ApproveAsync(token);
        for (var i = 0; i < 5; i++)
        {
            var partial = await CollectAsync(index, store, token);
            Assert.Equal(20, partial.Length);
        }
        Assert.Equal(20, (await store.Revisions(long.MaxValue, token)).Length);
        var selection = await store.SelectNewsAsync("ATOMUSDT", token);
        var cache = new NewsCache(store, new CandleBudget(), NewsFixture.Limits, token);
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
        var store = new ResearchStore(Connection);
        using var index = new ExchangeIndex(total);
        await ApproveAsync(token);
        var result = await CollectAsync(index, store, token);
        Assert.Equal(total, result.Length);
        var restarted = new ResearchStore(Connection);
        var selection = await restarted.SelectNewsAsync("ATOMUSDT", token);
        var cache = new NewsCache(restarted, new CandleBudget(), NewsFixture.Limits, token);
        var block = await cache.RangeAsync(selection, selection.Channels.Single(), 0, long.MaxValue, token);
        var completed = Assert.Single(block!.Coverage, x => x.Complete).Observed;
        var at = await cache.RangeAsync(selection, selection.Channels.Single(), 0, completed, token);
        var after = await cache.RangeAsync(selection, selection.Channels.Single(), 0, completed + 1, token);
        Assert.DoesNotContain(at!.Coverage, x => x.Complete);
        Assert.Equal(completed, Assert.Single(after!.Coverage, x => x.Complete).Observed);
    }

    private sealed class Pages(ResearchStore store) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var number = request.RequestUri!.AbsoluteUri == NewsFixture.Address("Bybit") ? 1 : 2;
            if (number == 2)
            {
                var first = Assert.Single(await store.Revisions(long.MaxValue, token));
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
        var store = new ResearchStore(Connection);
        using var pages = new Pages(store);
        await ApproveAsync(token);
        var result = await CollectAsync(pages, store, token);
        Assert.Equal(2, result.Length);
        var selection = await store.SelectNewsAsync("ATOMUSDT", token);
        var cache = new NewsCache(store, new CandleBudget(), NewsFixture.Limits, token);
        var block = await cache.RangeAsync(selection, selection.Channels.Single(), 0, long.MaxValue, token);
        Assert.NotEmpty(block!.Coverage);
        Assert.DoesNotContain(block.Coverage, interval => interval.Complete);
        var rows = (await store.Revisions(long.MaxValue, token)).OrderBy(x => x.Item.Title, StringComparer.Ordinal).ToArray();
        Assert.Equal(2, rows.Length);
        Assert.True(rows[0].Observed < rows[1].Observed);
        Assert.All(rows, row => Assert.Equal(row.Observed, row.Available));
    }

    [Fact]
    public async Task EarlierObservationMayCommitAfterTheLaterOne()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new ResearchStore(Connection);
        var publication = new Publication("Fed", "https://www.federalreserve.gov/a", "A", "v1", "Fed", 1);
        var id = Assert.Single(await store.Archive([publication], 30, token));
        Assert.Empty(await store.Revisions(30, token));
        await Task.WhenAll(store.Archive([publication], 10, token), store.Archive([publication], 20, token));
        var restarted = new ResearchStore(Connection);
        Assert.Empty(await restarted.Revisions(10, token));
        var first = Assert.Single(await restarted.Revisions(11, token));
        Assert.Equal(id, first.Id);
        Assert.Equal(10L, first.Available);
        Assert.Equal<long[]>([10L, 20L], (await restarted.ObservationTimes(30, token))[id]);
        Assert.Equal<long[]>([10L, 20L, 30L], (await restarted.ObservationTimes(31, token))[id]);
        Assert.Single(await restarted.Revisions(31, token));
    }

    [Fact]
    public async Task CancellationAndCatalogChangesCannotReplaceAnotherOwnersPinnedEvidence()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new ResearchStore(Connection);
        var start = DateTimeOffset.UnixEpoch.AddDays(1);
        var form = new Conditions("ATOMUSDT", "LONG", start, start.AddDays(1), 50, 500, 5, 50, 10, 10, 20);
        async Task<Research> Create(string owner)
        {
            var run = (await store.Create("same", JsonSerializer.SerializeToElement(1), form, _ => Task.FromResult("v"),
                owner: owner, profile: Guid.NewGuid(), token: token)).Run!;
            return (await store.Change(run, run with
            {
                ContextRead = true, Sequence = 2, Session = owner, MarketDigest = "market", DataVersion = "1-pin",
            }, token))!;
        }

        var first = await Create("first");
        var second = await Create("second");
        var catalog = await store.Sources(form.Symbol, token);
        var article = new Publication("Project", catalog[0].Url, "ATOM", "v1", "Cosmos", 2, form.Symbol);
        var ids = await store.Archive([article], 5, token);
        await store.Change(first, first with { Cancelling = true }, token);
        Assert.Null(await store.PinNews(first, "Project", ids, ["shared"], catalog, "first", token));
        Assert.Null(await store.PinNews(second with { Session = first.Session }, "Project", ids, ["shared"], catalog, "foreign", token));
        var pinned = Assert.IsType<NewsRow>(await store.PinNews(second, "Project", ids, ["shared"], catalog, "second", token));
        Assert.Null(await store.News(first.Id, token));
        await using var db = new ResearchDb(OwnerConnection);
        await db.Set<ProjectSourceRow>().Where(x => x.Symbol == form.Symbol)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "disabled"), token);
        var reopened = new ResearchStore(Connection);
        Assert.Empty(await reopened.Sources(form.Symbol, token));
        var retry = Assert.IsType<NewsRow>(await reopened.PinNews(second, "Project", [], [], [], "replacement", token));
        Assert.Equal(pinned.Digest, retry.Digest);
        Assert.Equal("second", retry.Report);
        Assert.Equal(pinned.Evidence, retry.Evidence);
        var directory = JsonSerializer.Deserialize<JsonElement>(retry.Evidence).GetProperty("directory");
        Assert.Equal(catalog[0].Url, directory[0].GetProperty("url").GetString());
        await store.Change(second, (second with { Probe = false }).Finish(ResearchStatus.MarketReady), token);
        Assert.Empty(await reopened.Archive("first", token));
        Assert.Equal(second.Id, Assert.Single(await reopened.Archive("second", token)).Id);
    }
}
