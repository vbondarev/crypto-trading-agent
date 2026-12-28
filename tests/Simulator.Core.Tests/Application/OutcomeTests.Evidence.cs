using Simulator.Application.Studies;
using Xunit;
using static Simulator.Application.Studies.Outcomes;

namespace Simulator.Core.Tests.Application;

public sealed partial class OutcomeTests
{
    [Fact]
    public void DelistingNeedsDirectEvidenceForThisContract()
    {
        static NewsAnalysis.Report News(string verb, string? proof)
        {
            var item = PublicationPhases.ClassifyPublic(new Publication("Bybit", "https://example.org",
                $"Bybit {verb} ABCUSDT perpetual contract at 1970-01-01 01:00 UTC", "", "BYBIT", 3600001));
            var revision = new Publication.Revision("id", item, 3600002, 3600003, "");
            var fact = new NewsAnalysis.Fact("test", 3600000, [revision])
            {
                Phases = [new(item.Phase, 3600003, null, null) { Confirmation = new(proof, "") }],
            };
            return new(0, 4000000, [], [new(fact, new(null, null, [], 0, null), false)], "");
        }
        Assert.Equal(new Delisting(3600000, 3600003, "id"), Confirmed(News("delisted", "id"), "ABCUSDT"));
        Assert.Null(Confirmed(News("will delist", "id"), "ABCUSDT"));
        Assert.Null(Confirmed(News("delisted", "id"), "DEFUSDT"));
        Assert.Null(Confirmed(News("delisted", null), "ABCUSDT"));
    }

    [Fact]
    public void NoFutureRecoveryOnPrefixAndNoRepricingOfMarks()
    {
        var prefix = Example(Candle(0, 99), Candle(1, 98));
        var longer = Example(Candle(0, 99), Candle(1, 98), Candle(2, 100));
        var before = Assert.Single(Evaluate(prefix, Options(), null, Token).Depths);
        var after = Assert.Single(Evaluate(longer, Options(), null, Token).Depths);
        Assert.Null(before.Recovery.Hit);
        Assert.Equal(2, after.Recovery.Hit);
        Assert.Equal(before, after with { Recovery = before.Recovery });
    }

    [Fact]
    public void ListsAreIndependentAndValidated()
    {
        var options = Options();
        Assert.True(options.Valid);
        var hash = options.Fingerprint;
        options.BounceDistances = [3];
        Assert.NotEqual(hash, options.Fingerprint);
        Assert.Equal(1, Assert.Single(options.Continuations));
        options.Horizons = [4, 4];
        Assert.False(options.Valid);
        options.Horizons = [12];
        options.Depths = [];
        Assert.False(options.Valid);
        options.Depths = [1];
        options.Costs = [new(1, 0)];
        Assert.False(options.Valid);
    }
}
