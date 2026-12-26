using Microsoft.EntityFrameworkCore;
using Xunit;
using Simulator.Persistence.Database;
using Simulator.Persistence.Entities;

namespace Simulator.Postgres.Tests;

public sealed class LandingFixtureTests : TestDatabase
{
    [Fact]
    public async Task OnlyTheZeroVolumeCandleSurvives()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new ResearchDb(OwnerConnection);
        await LandingFixture.ApplyAsync(db, "history", default, token);
        var row = await db.Set<CandleRow>().AsNoTracking().SingleAsync(token);
        Assert.Equal(0m, row.Volume);
        Assert.Equal("EARLYUSDT", (await db.Set<InstrumentRow>().SingleAsync(i => i.Id == row.InstrumentId, token)).Symbol);
    }

    [Theory]
    [InlineData("research195", false)]
    [InlineData("research195tests", true)]
    [InlineData("pair-research195", false)]
    [InlineData("research-ci", true)]
    public void RestrictsProject(string name, bool allowed) =>
        Assert.Equal(allowed, LandingFixture.IsTestProject(name));
}
