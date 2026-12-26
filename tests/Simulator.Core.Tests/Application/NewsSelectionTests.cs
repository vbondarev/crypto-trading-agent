using Simulator.Application.Storage.News;
using Xunit;

namespace Simulator.Core.Tests.Application;

public sealed class NewsSelectionTests
{
    private static readonly NewsDirectoryEntry Feed = new("feed", "publisher", "Name", "macro", "primary", "",
        false, "topic", "rss", "https://example.org/feed", "{}", Guid.NewGuid(), 7, "partial",
        true, true, "verified", "channel proof", null, null, null);

    [Fact]
    public void EmptyDirectoryHonorsCancellation()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();
        var error = Assert.Throws<OperationCanceledException>(() =>
            NewsSelection.Create(Guid.NewGuid(), 1, [], cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
    }

    [Fact]
    public void FirstPermittedRevisionWinsInDirectoryOrder()
    {
        var storage = Guid.NewGuid();
        var project = Feed with { Id = "Z", Category = "project", Asset = "coin:2", LinkStatus = "verified", LinkProof = "source proof" };
        var trial = Feed with { Id = "A", Automatic = false, Verification = "trial" };
        var selection = NewsSelection.Create(storage, 23,
            [project with { LinkProof = " " }, project, trial, project with { Epoch = 9 }], TestContext.Current.CancellationToken);

        Assert.Equal(storage, selection.Storage);
        Assert.Equal(23, selection.Generation);
        Assert.Empty(selection.Exclusions);
        Assert.Collection(selection.Channels, first =>
        {
            Assert.Equal("Z", first.Id);
            Assert.Equal("coin:2", first.Asset);
            Assert.Equal("source proof", first.Proof);
            Assert.Equal(7, first.Epoch);
            Assert.Equal(Feed.Revision, first.Revision);
        }, second =>
        {
            Assert.True(second.Trial);
            Assert.Null(second.Asset);
            Assert.Equal("channel proof", second.Proof);
            Assert.Equal("partial", second.Limitations);
        });
        Assert.Equal("Лимит каналов", selection.Limit(1).Exclusions["A"]);
    }

    [Fact]
    public void PublisherRestrictionOnlyOverridesReasonsForEligibleChannels()
    {
        var blocked = Feed with { Url = "https://blog.ethereum.org/feed" };
        var selection = NewsSelection.Create(Guid.NewGuid(), 1,
        [
            blocked with { Id = "off", Enabled = false, Reserve = true },
            blocked with { Id = "reserve", Reserve = true, Purpose = null },
            blocked with { Id = "format", Format = "unknown", Automatic = false },
            blocked with { Id = "manual", Automatic = false },
            blocked with { Id = "project", Category = "project", Asset = "coin:2", LinkStatus = "pending", LinkProof = "proof" },
            Feed with { Id = "bad", Parameters = "[]" },
            blocked,
        ], TestContext.Current.CancellationToken);

        Assert.Empty(selection.Channels);
        Assert.Equal("Выключен", selection.Exclusions["off"]);
        Assert.Equal("Резерв", selection.Exclusions["reserve"]);
        Assert.Equal("Нет адаптера", selection.Exclusions["format"]);
        Assert.Equal("Нет допуска", selection.Exclusions["manual"]);
        Assert.Equal("Нет однозначной связи с активом", selection.Exclusions["project"]);
        Assert.Equal("Не прошёл проверку параметров", selection.Exclusions["bad"]);
        Assert.Equal("Ограничения издателя", selection.Exclusions["feed"]);
    }
}
