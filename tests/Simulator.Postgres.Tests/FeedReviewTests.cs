using Simulator.WebApi.Integrations;
using Xunit;
using Simulator.Application.Storage.News;

namespace Simulator.Postgres.Tests;

public sealed class FeedReviewTests
{
    [Theory]
    [InlineData("blog.ethereum.org", true)]
    [InlineData("ETHEREUM.ORG.", true)]
    [InlineData("tether.io", true)]
    [InlineData("www.tether.to", true)]
    [InlineData("nottether.io", false)]
    public void PublisherRestriction(string host, bool blocked) => Assert.Equal(blocked, NewsChannel.Restricted(host));

    [Theory]
    [InlineData("", false)]
    [InlineData("<description> </description>", false)]
    [InlineData("<description>Details</description>", true)]
    public void TitleAloneIsNotEvidence(string body, bool usable)
    {
        var item = Assert.Single(NewsSource.Parse("review", "https://example.org/rss",
            $"<rss><channel><item><title>A</title><link>https://example.org/a</link>{body}</item></channel></rss>"));
        Assert.Equal(usable, FeedReview.HasContent(item));
    }
}
