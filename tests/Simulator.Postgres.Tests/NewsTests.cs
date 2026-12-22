using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Simulator.Application.Storage;
using Simulator.Application.Studies;
using Simulator.WebApi.Integrations;
using Xunit;

namespace Simulator.Postgres.Tests;

public sealed class NewsTests : TestDatabase
{
    private sealed class Feed(Func<Uri, HttpResponseMessage> handler) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(handler(request.RequestUri!));
        }
    }

    [Fact]
    public async Task CatalogReloadsWithoutRestartAndApplicationCannotApprove()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new ResearchStore(Connection);
        var atom = await store.Sources("ATOMUSDT", token);
        Assert.Equal(3, atom.Length);
        Assert.Equal(3, (await store.Sources("ETHUSDT", token)).Length);
        Assert.All(atom, row => Assert.True(NewsTransport.Trusted(row)));
        Assert.Empty(await store.Sources("UNKNOWNUSDT", token));
        var first = atom[0];
        await store.Observed(first, 23, token);
        Assert.Equal(23L, (await store.Sources(first.Symbol, token))[0].LastSuccess);
        await using var db = new ResearchDb(OwnerConnection);
        await db.Set<ProjectSourceRow>().Where(x => x.Url == first.Url).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "disabled"), token);
        Assert.Equal(2, (await store.Sources(first.Symbol, token)).Length);
        db.Add(first with { Url = "https://cosmos.network/test", Host = "cosmos.network", LastSuccess = null });
        await db.SaveChangesAsync(token);
        Assert.Contains(await store.Sources(first.Symbol, token), x => x.Url == "https://cosmos.network/test");
        await using var app = new ResearchDb(Connection);
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            app.Database.ExecuteSqlRawAsync("UPDATE project_sources SET status='verified'", token));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        db.Add(first with { Asset = "ambiguous", Url = "https://cosmos.network/other" });
        await db.SaveChangesAsync(token);
        Assert.Empty(await store.Sources(first.Symbol, token));
    }

    [Fact]
    public void ProjectRecordsRequireVerifiedHttpsAndValidContent()
    {
        var item = new ProjectSourceRow("TESTUSDT", "test", "https://example.org/", "example.org", "html", "proof", "verified", null);
        foreach (var url in new[] { "https://example.org.evil.test/", "http://example.org/", "https://user@example.org/",
            "https://example.org:8443/", "https://127.0.0.1/", "https://[::1]/" })
        {
            Assert.False(NewsTransport.Trusted(item with { Url = url }));
        }
        foreach (var ip in new[] { "127.0.0.1", "10.0.0.1", "172.16.0.1", "192.168.1.2", "169.254.169.254", "::1", "100.64.0.1" })
        {
            Assert.False(NewsTransport.Public(IPAddress.Parse(ip)));
        }
        Assert.Throws<InvalidDataException>(() => NewsSource.Parse("Project", item.Url, "<title>Page Not Found</title>", item));
        Assert.False(NewsTransport.Trusted(item with { Status = "disabled" }));
        using var transport = NewsTransport.Handler();
        Assert.False(transport.AllowAutoRedirect);
    }

    [Theory]
    [InlineData("Bybit")]
    [InlineData("OKX")]
    public async Task DeepPagesStopOnlyAfterTwoOldPages(string source)
    {
        var requests = 0;
        using var feed = new Feed(uri =>
        {
            requests++;
            Assert.Equal(NewsSource.Address(source, requests), uri.AbsoluteUri);
            var time = requests is 1 or 6 or 7 ? 5 : 101;
            var list = Enumerable.Range(0, 20).Select(i => new
            {
                url = (source == "Bybit" ? "https://announcements.bybit.com/" : "https://www.okx.com/") + requests + "-" + i,
                title = "SOL", publishTime = time, pTime = time,
            });
            var json = JsonSerializer.Serialize(new { retCode = 0, code = "0", result = new { list, total = 900 },
                data = new[] { new { details = list, totalPage = "45" } } });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        });
        using var client = feed.CreateClient("test");
        var result = await NewsSource.Exchange(client, source, 100, TestContext.Current.CancellationToken);
        Assert.Equal(7, requests);
        Assert.Equal(140, result.Items.Length);
        Assert.Contains("предыстории", result.Coverage.Status);
    }

    [Theory]
    [InlineData("CPI", "CUUR0000SA0")]
    [InlineData("Jobs", "CES0000000001")]
    public async Task BlsSeriesIsNotAnEvent(string source, string series)
    {
        using var feed = new Feed(uri => uri.Host == "www.bls.gov" ? new(HttpStatusCode.Forbidden) :
            new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new
            {
                status = "REQUEST_SUCCEEDED", Results = new { series = new[] { new { seriesID = series, data = new[] { new { value = "15" }, new { value = "-" } } } } },
            })) });
        var batch = await new NewsSource(feed).Load(source, [], 0, TestContext.Current.CancellationToken);
        var row = Assert.Single(batch.Items);
        Assert.Equal("BLS-Series", row.Source);
        Assert.Null(row.Published);
        Assert.Empty(NewsAnalysis.Select([new("sample", row, 1, 1, "archive")], NewsSource.Channels, "SOLUSDT", 0, 100));
    }

    [Fact]
    public void HiddenPagesCannotChangeTheModelResponse()
    {
        static string Model(string status)
        {
            var coverage = NewsAnalysis.Coverage(new(), ["Bybit"], 0, 100);
            var result = NewsAnalysis.Calculate([], coverage, [], 0, 100, TestContext.Current.CancellationToken)
                with { Acquisition = [new("Bybit", status)] };
            var json = JsonSerializer.Serialize(result, ResearchStore.Json);
            return MarketMcp.Model(new NewsRow
            {
                RunId = Guid.Empty, Digest = ResearchStore.Hash(json), Evidence = "hidden", Report = json, Sources = "Bybit",
            });
        }
        var empty = Model("Пустая выдача");
        Assert.Equal(empty, Model("Повтор страницы"));
        Assert.DoesNotContain("hidden", empty);
        using var body = JsonDocument.Parse(empty);
        Assert.Equal(0, body.RootElement.GetProperty("count").GetInt32());
        Assert.Equal(0, body.RootElement.GetProperty("controls").GetInt32());
    }

    [Fact]
    public async Task RepeatedPageLimitAndCancellationAreDistinct()
    {
        using var feed = new Feed(_ => new(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"retCode":0,"result":{"list":[{"title":"SOL","url":"https://announcements.bybit.com/a","publishTime":123}]}}"""),
        });
        using var client = feed.CreateClient("news");
        var token = TestContext.Current.CancellationToken;
        var repeated = await NewsSource.Exchange(client, "Bybit", 0, token);
        Assert.Single(repeated.Items);
        Assert.Contains("Повтор", repeated.Coverage.Status);
        using var limited = new Feed(_ => new(HttpStatusCode.TooManyRequests));
        using var busy = limited.CreateClient("news");
        Assert.Contains("Лимит", (await NewsSource.Exchange(busy, "OKX", 0, token)).Coverage.Status);
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NewsSource.Exchange(client, "Bybit", 0, stop.Token));
    }

    [Fact]
    public async Task ConcurrentObservationsRetainOldRevisionWithoutRefetch()
    {
        var store = new ResearchStore(Connection);
        var token = TestContext.Current.CancellationToken;
        var item = new Publication("Fed", "https://www.federalreserve.gov/a", "A", "v1", "Fed", 1);
        var keys = await Task.WhenAll(store.Archive([item], 10, token), store.Archive([item], 10, token));
        Assert.Equal(keys[0], keys[1]);
        await store.Archive([item with { Text = "v2" }], 20, token);
        var reopened = new ResearchStore(Connection);
        Assert.Equal("v1", Assert.Single(await reopened.Revisions(20, token)).Item.Text);
        Assert.Equal(2, (await reopened.Revisions(21, token)).Length);
    }

    [Theory]
    [InlineData("Fed", "www.federalreserve.gov")]
    [InlineData("CPI", "www.bls.gov")]
    [InlineData("Jobs", "www.bls.gov")]
    [InlineData("Project", "blog.ethereum.org")]
    public void OnlyOfficialRssLinksAreAccepted(string source, string host)
    {
        var address = source == "Project" ? "https://blog.ethereum.org/en/feed.xml" : NewsSource.Address(source);
        var xml = $"<rss><channel><item><title>News</title><link>https://{host}/news</link></item></channel></rss>";
        Assert.Null(Assert.Single(NewsSource.Parse(source, address, xml)).Published);
        Assert.Throws<InvalidDataException>(() => NewsSource.Parse(source, address, xml.Replace(host, "example.org")));

    }

    [Fact]
    public void ExchangeAnnouncementsPreservePublicationTimeAndOrigin()
    {
        const string bybit = """{"retCode":0,"result":{"list":[{"title":"SOL","url":"https://announcements.bybit.com/a","publishTime":123}]}}""";
        const string okx = """{"code":"0","data":[{"details":[{"title":"SOL","url":"https://www.okx.com/a","pTime":"456"}]}]}""";
        Assert.Equal(123L, Assert.Single(NewsSource.Parse("Bybit", "", bybit)).Published);
        Assert.Equal(456L, Assert.Single(NewsSource.Parse("OKX", "", okx)).Published);
    }
}
