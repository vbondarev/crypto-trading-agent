using Simulator.Contracts.Studies;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Simulator.Application.Studies;
using Simulator.WebApi.Integrations;
using Simulator.DatabaseHosting.Integrations;
using Xunit;
using Simulator.Persistence.Database;
using Simulator.Persistence.Entities;
using Simulator.Application.Storage.News;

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
        var store = new TestStores(Connection);
        var atom = await store.Contexts.Sources("ATOMUSDT", token);
        Assert.Equal(3, atom.Length);
        Assert.Equal(3, (await store.Contexts.Sources("ETHUSDT", token)).Length);
        Assert.All(atom, row => Assert.True(NewsTransport.Trusted(row)));
        Assert.Empty(await store.Contexts.Sources("UNKNOWNUSDT", token));
        var first = atom[0];
        await store.Contexts.Observed(first, 23, token);
        Assert.Equal(23L, (await store.Contexts.Sources(first.Symbol, token))[0].LastSuccess);
        await using var db = new ResearchDb(OwnerConnection);
        await db.Set<ProjectSourceRow>().Where(x => x.Url == first.Url).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "disabled"), token);
        Assert.Equal(2, (await store.Contexts.Sources(first.Symbol, token)).Length);
        var row = await db.Set<ProjectSourceRow>().AsNoTracking().SingleAsync(x => x.Url == first.Url && x.Symbol == first.Symbol, token);
        db.Add(row with { Url = "https://cosmos.network/test", Host = "cosmos.network", Status = first.Status, LastSuccess = null });
        await db.SaveChangesAsync(token);
        Assert.Contains(await store.Contexts.Sources(first.Symbol, token), x => x.Url == "https://cosmos.network/test");
        await using var app = new ResearchDb(Connection);
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            app.Database.ExecuteSqlRawAsync("UPDATE project_sources SET status='verified'", token));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        db.Add(row with { Asset = "ambiguous", Url = "https://cosmos.network/other", Status = first.Status });
        await db.SaveChangesAsync(token);
        Assert.Empty(await store.Contexts.Sources(first.Symbol, token));
    }

    [Fact]
    public void ProjectRecordsRequireVerifiedHttpsAndValidContent()
    {
        var item = new ProjectSource("TESTUSDT", "test", "https://example.org/", "example.org", "html", "proof", "verified", null);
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
            Assert.Equal(NewsFixture.Address(source, requests), uri.AbsoluteUri);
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
        var result = await NewsSource.Exchange(client, NewsFixture.Exchange(source), NewsFixture.Limits, 100, TestContext.Current.CancellationToken);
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
        using var client = feed.CreateClient("news");
        var channel = NewsFixture.Exchange("Bybit") with
        {
            Id = source, Format = "bls1", Url = "https://api.bls.gov/publicAPI/v1/timeseries/data/" + series,
            Parameters = "{}",
        };
        var row = Assert.Single(await NewsSource.SeriesAsync(client, channel, null, 0, 100, TestContext.Current.CancellationToken));
        Assert.Equal("Значение ряда", row.Phase);
        Assert.Null(row.Published);
        Assert.Empty(NewsAnalysis.Select([new("sample", row, 1, 1, "archive")], NewsFixture.Channels, "SOLUSDT", 0, 100));
    }

    private sealed class SeriesHandler(bool fred, bool denied) : HttpMessageHandler
    {
        internal int Requests;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            string body;
            if (fred)
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri!.Query);
                Assert.Equal("synthetic-fred", query["api_key"].ToString());
                Assert.Equal("PAYEMS", query["series_id"].ToString());
                var date = query["realtime_start"].ToString();
                var value = date == "2024-06-01" ? "100" : "101";
                body = JsonSerializer.Serialize(new
                {
                    observations = new[] { new { date = "2024-05-01", realtime_start = date, realtime_end = date, value } },
                });
            }
            else
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("https://api.bls.gov/publicAPI/v2/timeseries/data/", request.RequestUri!.AbsoluteUri);
                using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                Assert.Equal("synthetic-bls", payload.RootElement.GetProperty("registrationkey").GetString());
                Assert.Equal("2024", payload.RootElement.GetProperty("startyear").GetString());
                Assert.Equal("CES0000000001", payload.RootElement.GetProperty("seriesid")[0].GetString());
                body = """{"status":"REQUEST_SUCCEEDED","Results":{"series":[{"seriesID":"CES0000000001","data":[{"year":"2024","period":"M05","value":"100"}]}]}}""";
            }
            return denied ? new(HttpStatusCode.Forbidden) { Content = new StringContent("synthetic-fred synthetic-bls") }
                : new(HttpStatusCode.OK) { Content = new StringContent(body) };
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task KeyedSeriesRemainReferenceData(bool fred)
    {
        var token = TestContext.Current.CancellationToken;
        var channel = NewsFixture.Exchange("Bybit") with
        {
            Id = fred ? "PAYEMS" : "employment", Format = fred ? "fred" : "bls2",
            Url = fred ? "https://api.stlouisfed.org/fred/series/observations" :
                "https://api.bls.gov/publicAPI/v2/timeseries/data/CES0000000001",
            Parameters = """{"series":"PAYEMS","agency":"BLS","unit":"thousands"}""",
        };
        var credentials = new RoleProjection { Bls = "synthetic-bls", Fred = "synthetic-fred" };
        using var handler = new SeriesHandler(fred, false);
        using var client = new HttpClient(handler);
        var june = new DateTimeOffset(2024, 6, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var july = june + 30 * NewsDay.Width;
        Assert.Empty(await NewsSource.SeriesAsync(client, channel, null, june, july, token));
        Assert.Equal(0, handler.Requests);
        var first = Assert.Single(await NewsSource.SeriesAsync(client, channel, credentials, june, july, token));
        Assert.DoesNotContain("synthetic-", JsonSerializer.Serialize(first));
        Assert.Null(first.Published);
        if (fred)
        {
            var revised = Assert.Single(await NewsSource.SeriesAsync(client, channel, credentials, july, july + NewsDay.Width, token));
            Assert.NotEqual(ResearchProtocol.Hash(first.Text), ResearchProtocol.Hash(revised.Text));
            using var old = JsonDocument.Parse(first.Text);
            using var next = JsonDocument.Parse(revised.Text);
            Assert.Equal("2024-05-01", next.RootElement.GetProperty("period").GetString());
            Assert.Equal(100, old.RootElement.GetProperty("value").GetDecimal());
            Assert.Equal(101, next.RootElement.GetProperty("value").GetDecimal());
            Assert.Equal("2024-07-01", next.RootElement.GetProperty("vintage").GetString());
            Assert.DoesNotContain("synthetic-", JsonSerializer.Serialize(revised));
        }
        using var denied = new HttpClient(new SeriesHandler(fred, true));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            NewsSource.SeriesAsync(denied, channel, credentials, june, july, token));
        Assert.DoesNotContain("synthetic-", error.ToString());
    }

    [Fact]
    public void HiddenPagesCannotChangeTheModelResponse()
    {
        static string Model(string status)
        {
            var coverage = NewsAnalysis.Coverage(new(), ["Bybit"], 0, 100);
            var result = NewsAnalysis.Calculate([], coverage, [], 0, 100, TestContext.Current.CancellationToken)
                with { Acquisition = [new("Bybit", status)] };
            var json = JsonSerializer.Serialize(result, ResearchProtocol.Json);
            return MarketMcp.Model(new PinnedNews("Bybit", "hidden", json, ResearchProtocol.Hash(json)), 20);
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
        var repeated = await NewsSource.Exchange(client, NewsFixture.Exchange("Bybit"), NewsFixture.Limits, 0, token);
        Assert.Single(repeated.Items);
        Assert.Contains("Повтор", repeated.Coverage.Status);
        using var limited = new Feed(_ => new(HttpStatusCode.TooManyRequests));
        using var busy = limited.CreateClient("news");
        Assert.Contains("Лимит", (await NewsSource.Exchange(busy, NewsFixture.Exchange("OKX"), NewsFixture.Limits, 0, token)).Coverage.Status);
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NewsSource.Exchange(client, NewsFixture.Exchange("Bybit"), NewsFixture.Limits, 0, stop.Token));
    }

    [Fact]
    public async Task ConcurrentObservationsRetainOldRevisionWithoutRefetch()
    {
        var store = new TestStores(Connection);
        var token = TestContext.Current.CancellationToken;
        var item = new Publication("Fed", "https://www.federalreserve.gov/a", "A", "v1", "Fed", 1);
        var keys = await Task.WhenAll(store.Contexts.Archive([item], 10, token), store.Contexts.Archive([item], 10, token));
        Assert.Equal(keys[0], keys[1]);
        await store.Contexts.Archive([item with { Text = "v2" }], 20, token);
        var reopened = new TestStores(Connection);
        Assert.Equal("v1", Assert.Single(await reopened.Contexts.Revisions(20, token)).Item.Text);
        Assert.Equal(2, (await reopened.Contexts.Revisions(21, token)).Length);
    }

    [Theory]
    [InlineData("Fed", "www.federalreserve.gov")]
    [InlineData("CPI", "www.bls.gov")]
    [InlineData("Jobs", "www.bls.gov")]
    [InlineData("Project", "blog.ethereum.org")]
    public void OnlyOfficialRssLinksAreAccepted(string source, string host)
    {
        var address = source == "Project" ? "https://blog.ethereum.org/en/feed.xml" : NewsFixture.Address(source);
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
