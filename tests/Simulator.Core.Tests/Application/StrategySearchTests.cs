using Simulator.Application.Studies;
using Simulator.Contracts.Studies;
using Xunit;
using static Simulator.Application.Studies.StrategySearch;

namespace Simulator.Core.Tests.Application;

public sealed class StrategySearchTests
{
    [Fact]
    public void IdentityIgnoresPresentationAndEquivalentOrderOnly()
    {
        var entry = new StrategyStep("entry", ["close", "volume"], new() { ["x"] = 1, ["y"] = 2 });
        var exit = new StrategyStep("stop", [], new() { ["atr"] = 2 });
        var original = new StrategyIdea("A", "H", [entry, exit]);
        var same = new StrategyIdea("B", "alternative", [
            new("entry", ["volume", "close"], new() { ["y"] = 2.000m, ["x"] = 1.0m }), exit]);
        Assert.Equal(original.Fingerprint(), same.Fingerprint());
        Assert.NotEqual(original.Fingerprint(), (original with { Steps = [exit, entry] }).Fingerprint());
        Assert.NotEqual(original.Fingerprint(), (original with { Steps = [entry, exit with { Action = "take" }] }).Fingerprint());
        Assert.NotEqual(original.Fingerprint(), (original with { Steps = [entry, exit with { Parameters = new() { ["atr"] = 3 } }] }).Fingerprint());
        Assert.Throws<ArgumentException>(() => (original with { ParentId = Guid.NewGuid() }).Fingerprint());
    }

    [Fact]
    public void EachMaterialChangeMakesANewCheck()
    {
        var form = new Conditions("SOLUSDT", "LONG", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1),
            20, 200, 3, 10, 5, 6, 8);
        var terms = new CalculationTerms("H1", "D1", "full", "1", 0.1m, 0);
        var key = terms.Fingerprint(form);
        Assert.Equal(key, (terms with { FeePercent = 0.100m }).Fingerprint(form with { Gain = 5.0m }));
        foreach (var changed in new[] { form with { End = form.End.AddDays(1) }, form with { Side = "SHORT" },
            form with { Symbol = "BTCUSDT" }, form with { Leverage = 4 }, form with { Deposit = 10 } })
        {
            Assert.NotEqual(key, terms.Fingerprint(changed));
        }
        foreach (var changed in new[] { terms with { DataVersion = "D2" }, terms with { Rules = "ticks" },
            terms with { EngineVersion = "2" }, terms with { FeePercent = 0 }, terms with { Interval = "H4" },
            terms with { SlippagePercent = 0.1m } })
        {
            Assert.NotEqual(key, changed.Fingerprint(form));
        }
    }

    [Fact]
    public async Task SelectionSkipsWithoutDispatchingAndDistinguishesExhaustion()
    {
        var job = new StrategyJob("owner", Guid.NewGuid(), "alt");
        var tried = new List<string>();
        var candidates = new[] { "duplicate", "reserved", "new", "later" }.Select(name =>
            new StrategyCandidate(new(name, "same", [new(name, [], [])]), new("H1", "d", "r", "v", 0, 0)));

        var next = await StrategySearch.NextAsync(Reserve, job, candidates, TestContext.Current.CancellationToken);
        Assert.Equal("new", next!.Candidate.Idea.Name);
        Assert.Equal(["duplicate", "reserved", "new"], tried);
        Assert.Null(await StrategySearch.NextAsync(Reserve, job, candidates.Take(2), TestContext.Current.CancellationToken));
        Task<StrategyLease?> Reserve(StrategyJob job, StrategyCandidate candidate, CancellationToken token)
        {
            tried.Add(candidate.Idea.Name);
            return Task.FromResult<StrategyLease?>(candidate.Idea.Name == "new"
                ? new(Guid.NewGuid(), Guid.NewGuid(), true, DateTime.UtcNow.AddMinutes(1)) : null);
        }
    }
}
