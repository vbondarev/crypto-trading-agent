using System.Globalization;
using System.Text;
using System.Text.Json;
using Analytics.Commands;
using Simulator.Application.Studies;
using Simulator.Core.Exits;
using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;
using Simulator.Core.Signals;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Indicators;
using Xunit;

namespace Simulator.Core.Tests.Replay;

public sealed class ExitResearchTests
{
    private static string? Archive => Environment.GetEnvironmentVariable("SIMULATOR_EXIT_RESEARCH_ARCHIVE");
    public static bool HasArchive => !string.IsNullOrWhiteSpace(Archive);

    private static string Directory => TestFixtures.DirectoryFor("S02.13");

    public static TheoryData<string> SyntheticCases() => TestFixtures.Names(Directory, id: "label", nested: true);

    [Theory]
    [MemberData(nameof(SyntheticCases))]
    public void SyntheticStudiesMatchPinnedReference(string label)
    {
        var scenario = TestFixtures.Case(Directory, label, id: "label", nested: true);
        var fixture = ExitResearchFixture.Read(scenario.GetProperty("input"));
        fixture.Verify(scenario.GetProperty("expected"));
    }

    [Fact]
    public void PreparedFiltersOwnTheEvaluatedPlan()
    {
        var scenario = TestFixtures.Case(Directory, "takes-stops-and-coverage", id: "label", nested: true);
        var fixture = ExitResearchFixture.Read(scenario.GetProperty("input"));
        var externalFilters = fixture.Plan!.Filters.ToDictionary();
        var externalTakes = fixture.Plan.TakeProfits.ToArray();
        var plan = fixture.Plan with { Filters = externalFilters, TakeProfits = externalTakes };
        var prepared = ExitResearch.PrepareFilters(fixture.Data, plan);
        externalFilters.Clear();
        externalTakes[0] = externalTakes[0] with { Profit = 1 };
        var first = ExitResearch.RunMatrix(prepared);
        var training = first.Pairs[0].Windows["train"];
        training[0].Engine.Grid!.Offsets[0] = .25;
        var takes = training.First(result => result.Engine.PartialExit is not null).Engine.PartialExit!.Takes;
        takes[0] = takes[0] with { Offset = .25 };
        fixture.Verify(scenario.GetProperty("expected"), ExitResearch.RunMatrix(prepared));
    }

    [Fact]
    public void FrozenSignalPriceCountAndFundingAreValidated()
    {
        Candle price = new(0, 100, 100, 100, 100);
        Candle[] prices = [price, price with { StartMs = PreparedReplay.MinuteMs }];
        var input = new ExitResearchData(prices.Select(candle => new HistoryBar(candle)).ToArray(), prices,
            PreparedReplay.MinuteMs, 2 * PreparedReplay.MinuteMs, new(.01m, .01, .01, 1), new Dictionary<long, double>(), 480);
        byte[] Csv(string lines) => Encoding.UTF8.GetBytes("entry_id,signal_close_ms,signal_close_usdt\n" + lines);
        Assert.Throws<InvalidDataException>(() => input.ReadEntrySignals(Csv("c,120000,99\n"), "c", 1));
        Assert.Throws<InvalidDataException>(() => input.ReadEntrySignals(Csv("c,60000,100\n"), "c", 1));
        Assert.Throws<InvalidDataException>(() => input.ReadEntrySignals(Csv("c,120000,100\nc,120000,100\n"), "c", 2));
        Assert.Throws<InvalidDataException>(() => input.ReadEntrySignals(Csv("c,120000,100\n"), "missing", 1));
        Assert.Throws<InvalidDataException>(() => input.ReadEntrySignals(Csv("c,120000,100\n"), "c", 2));
        Assert.Equal(120000, Assert.Single(input.ReadEntrySignals(Csv("c,120000,100\n"), "c", 1).Times));
        Assert.Throws<InvalidDataException>(() => new ExitResearchData(prices.Select(candle => new HistoryBar(candle)).ToArray(),
            prices, 0, 2 * PreparedReplay.MinuteMs, new(.01m, .01, .01, 1), new Dictionary<long, double>(), 480));
        Assert.Throws<InvalidDataException>(() => new ExitResearchData(prices.Select(candle => new HistoryBar(candle)).ToArray(),
            prices, PreparedReplay.MinuteMs, 2 * PreparedReplay.MinuteMs, new(.01m, .01, .01, 1),
            new Dictionary<long, double> { [PreparedReplay.MinuteMs] = 0 }, 480));
    }

    [Theory(SkipUnless = nameof(HasArchive), Skip = "NEEDS_DATA: SIMULATOR_EXIT_RESEARCH_ARCHIVE")]
    [InlineData("annual")]
    [InlineData("two-days")]
    [InlineData("seven-days")]
    [Trait("Profile", "Archive")]
    public void AnnualAndShortenedSolUsdtStudiesMatchPinnedReference(string label)
    {
        var fixture = ExitResearchFixture.Read(TestFixtures.ReadVerified(Archive!, label + ".json"));
        var result = fixture.Verify(TestFixtures.ReadVerified(Archive!, label + "-expected.json"));
        if (label == "annual")
        {
            Assert.Equal(525600, (result!.EndMs - result.StartMs) / PreparedReplay.MinuteMs);
            Assert.Equal(1095, result.FundingRecords);
            Assert.Equal("8aa07667314556947d9fc59635f8daeb4166a606ca022552c97581c02fb24f79", fixture.Entries.Sha256);
            var pair = Assert.Single(result.Pairs);
            Assert.Equal("own-35-65/regular", pair.SelectedOnTraining);
            Assert.Equal(pair.SelectedOnTraining, Assert.Single(pair.Windows["validation"]).Case);
            Assert.Equal(pair.SelectedOnTraining, Assert.Single(pair.Windows["year"]).Case);
            Assert.Equal("REJECTED", pair.Validation.Status);
            Assert.Equal("nonpositive_net", pair.Validation.Reason);
        }
    }
}
