using System.Text.Json;
using Simulator.Core.Replay;
using Simulator.Core.Tests.Fixtures;
using Xunit;

namespace Simulator.Core.Tests.Replay;

public sealed class ExecutionRegressionTests
{
    private static string Directory => TestFixtures.DirectoryFor("ExecutionRegressions");

    public static TheoryData<string> Cases() => TestFixtures.Names(Directory);

    [Theory]
    [InlineData(-.01, null, "pull_up")]
    [InlineData(double.NaN, null, "pull_up")]
    [InlineData(1d, null, "pull_up")]
    [InlineData(.02, 0d, "pull_up")]
    [InlineData(.02, null, "unknown")]
    public void InvalidFirstLimitIsRejectedDuringPreparation(double offset, double? pullUp, string priority)
    {
        Candle[] prices = [new(0, 100, 100, 100, 100)];
        var options = new ReplayOptions(100, 1, 0, 0, .1, FirstOrderOffset: offset)
        {
            Grid = new([0], [1], PullUp: pullUp, LimitEntryPriority: priority),
        };
        Assert.Throws<ArgumentException>(() =>
            new PreparedReplay(prices, prices, 0, PreparedReplay.MinuteMs, [PreparedReplay.MinuteMs],
                new(.01m, .01, .01, 1), options));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ExecutionAndStatisticsMatchPinnedReference(string name)
    {
        var scenario = TestFixtures.Case(Directory, name);
        var fixture = MoneyFixture.Read(scenario.GetProperty("input"));
        var expected = scenario.GetProperty("expected").Deserialize<GridExpectation>(S01Fixture.Json)!;
        var prepared = fixture.Prepare();
        var events = new List<GridEvent>();
        var actual = ReplayEngine.RunSeries(prepared, events.Add);
        GridComparison.Verify(expected, actual, events, fixture.Instrument, fixture.Options, withSignalActions: true);

        if (!scenario.TryGetProperty("statistics", out var stats))
        {
            return;
        }

        var report = ReplayEngine.RunReport(prepared);
        GridComparison.VerifyResult(expected.Series, report.Replay, fixture.Instrument, fixture.Options, withSignalActions: true);
        Assert.Equal(stats.GetProperty("equityDrawdown").GetDouble(), report.Statistics.EquityDrawdown, S01Fixture.MoneyTolerance);
        Assert.Equal(stats.GetProperty("tradeMpu").GetDouble(), report.Statistics.TradeMpu, S01Fixture.MoneyTolerance);
        Assert.Equal(stats.GetProperty("netMarkMpu").GetDouble(), report.Statistics.NetMarkMpu, S01Fixture.MoneyTolerance);
        Assert.Equal(stats.GetProperty("minuteCloseMpu").GetDouble(), report.Statistics.MinuteCloseMpu, S01Fixture.MoneyTolerance);
        if (stats.TryGetProperty("closedTradeMpu", out var closedTradeMpu))
        {
            Assert.Equal(closedTradeMpu.GetArrayLength(), report.Trades.Count);
            for (var index = 0; index < report.Trades.Count; index++)
            {
                Assert.Equal(closedTradeMpu[index].GetDouble(), report.Trades[index].TradeMpu, S01Fixture.MoneyTolerance);
            }
        }
    }
}
