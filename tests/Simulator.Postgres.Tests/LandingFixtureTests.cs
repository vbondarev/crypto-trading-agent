using System.Text.Json;
using Simulator.Contracts.Studies;
using Microsoft.EntityFrameworkCore;
using Xunit;
using Simulator.Persistence.Database;

namespace Simulator.Postgres.Tests;

public sealed class LandingFixtureTests : TestDatabase
{
    [Fact]
    public async Task OnlyTheZeroVolumeCandleSurvives()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        await LandingFixture.ApplyAsync(db, "history", default, token);
        var row = await db.CandleVersions.AsNoTracking().SingleAsync(token);
        Assert.Equal(0m, row.Volume);
        Assert.Equal("EARLYUSDT", (await db.Instruments.SingleAsync(i => i.Id == row.InstrumentId, token)).Symbol);
    }

    [Fact]
    public async Task ArchiveRecordsNewsOnceAcrossRetries()
    {
        var token = TestContext.Current.CancellationToken;
        var store = Stores();
        var form = new Conditions("SOLUSDT", "LONG", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1), 50, 500, 5, 50, 10, 10, 20);
        await store.Research.Create("fixture", JsonSerializer.SerializeToElement(1), form, _ => Task.FromResult("v"), owner: "fixture:ci", token: token);
        await using var db = new ResearchDb(OwnerConnection);
        await LandingFixture.ApplyAsync(db, "archive", JsonSerializer.SerializeToElement(Array.Empty<int>()), token);
        await LandingFixture.ApplyAsync(db, "archive", JsonSerializer.SerializeToElement(Array.Empty<int>()), token);
        Assert.Equal(2, (await db.NewsEpochs.SingleAsync(token)).Generation);
        Assert.True((await db.PublicationVersions.SingleAsync(token)).BodyBytes > 0);
        Assert.True((await db.NewsFacts.SingleAsync(token)).FactBytes > 0);
    }

    [Theory]
    [InlineData("research195", false)]
    [InlineData("research195tests", true)]
    [InlineData("pair-research195", false)]
    [InlineData("research-ci", true)]
    public void RestrictsProject(string name, bool allowed) =>
        Assert.Equal(allowed, LandingFixture.IsTestProject(name));
}
