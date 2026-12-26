using System.Net;
using Microsoft.EntityFrameworkCore;
using Simulator.WebApi.Integrations;
using Xunit;
using Simulator.Application.Storage.Database;
using Simulator.Application.Storage.Entities;
using Simulator.Application.Storage.Repositories;

namespace Simulator.Postgres.Tests;

public sealed class ProjectEventsTests : TestDatabase
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class ProjectFeed : HttpMessageHandler, IHttpClientFactory
    {
        internal readonly System.Collections.Concurrent.ConcurrentQueue<Uri> Requests = new();
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Requests.Enqueue(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<rss><channel><title>Synthetic feed</title></channel></rss>"),
            });
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task EventsRequestsOnlyAdmittedProjectChannelFromEmptyArchive(bool enabled, bool bound)
    {
        await using var db = new ResearchDb(OwnerConnection);
        await db.Database.ExecuteSqlRawAsync("UPDATE news_channels SET enabled=false", Token);
        const string channel = "project-4";
        var store = new ResearchStore(Connection);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE news_channels SET format='rss' WHERE id='project-4';
            UPDATE project_sources SET format='rss' WHERE channel_id='project-4';
            """, Token);
        if (!bound)
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE coins SET instrument_id=NULL WHERE id=2", Token);
        }
        if (enabled)
        {
            Assert.Equal(1, await db.Database.ExecuteSqlAsync($"""
                UPDATE news_channels SET enabled=true, automatic=true, verification='verified',
                    checked_at=now(), proof='checked' WHERE id={channel}
                """, Token));
        }

        var admitted = enabled && bound;
        Assert.Equal(admitted, (await store.SelectNewsAsync("ETHUSDT", Token)).Channels.Any(x => x.Id == channel));
        Assert.DoesNotContain((await store.SelectNewsAsync("ETHUSDT", Token, Guid.NewGuid())).Channels, x => x.Id == channel);
        using var feed = new ProjectFeed();
        var limits = NewsFixture.Limits;
        var source = new NewsSource(feed, limits, new NewsCache(store, new CandleBudget(), limits, Token));
        var start = DateTimeOffset.UnixEpoch.AddDays(1);
        var (run, _, before, after, _) = await NewsDeliveryProbe.ExerciseAsync(store, source, start, start.AddDays(1), "owner", Token);
        Assert.True(await db.Database.SqlQueryRaw<bool>("""
            SELECT (SELECT count(*)=100 FROM coins) AND (SELECT count(*)=6 FROM project_sources)
                AND NOT has_table_privilege('research_app','coins','INSERT,UPDATE,DELETE')
                AND NOT has_table_privilege('research_app','project_sources','INSERT,UPDATE,DELETE')
                AND NOT has_column_privilege('research_app','project_sources','asset','UPDATE')
                AND NOT has_column_privilege('research_app','news_channels','automatic','UPDATE') AS "Value"
            """).SingleAsync(Token));
        var report = MarketMcp.ReadReport(Assert.IsType<NewsRow>(await store.News(run.Id, Token)));
        Assert.Equal(admitted ? 1 : 0, after - before);
        if (admitted)
        {
            Assert.Equal(new Uri("https://project.example.org/4"), Assert.Single(feed.Requests));
            Assert.Equal(channel, Assert.Single(report.Roles!).Id);
            Assert.Contains(report.Acquisition!, item => item.Source == channel);
        }
        else
        {
            Assert.Contains(report.Coverage, item => item.Source == "project" && item.Status.Contains("пробел", StringComparison.Ordinal));
            Assert.Empty(feed.Requests);
            Assert.Empty(report.Roles!);
            Assert.DoesNotContain(report.Acquisition!, item => item.Source == channel);
        }
    }
}
