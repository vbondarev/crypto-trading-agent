using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;
using Simulator.Core.History;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;
using Simulator.Core.Signals;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Replay;
using Simulator.Core.Veles;
using Xunit;

namespace Simulator.Core.Tests.Veles;

public sealed class VelesComparisonTests
{
    private static string Small(string file) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "S02.12", file);
    private static string? Archive => Environment.GetEnvironmentVariable("SIMULATOR_VELES_ARCHIVE");
    public static bool HasArchive => !string.IsNullOrWhiteSpace(Archive);

    private static string Directory => TestFixtures.DirectoryFor("S02.12");

    public static TheoryData<string> SyntheticCases() => TestFixtures.Names(Directory, id: "label");

    [Theory]
    [MemberData(nameof(SyntheticCases))]
    public void SyntheticComparisonsMatchPinnedReference(string label)
    {
        var scenario = TestFixtures.Case(Directory, label, id: "label");
        var fixture = VelesFixture.Read(scenario.GetProperty("input"));
        if (scenario.TryGetProperty("duplicate", out _))
        {
            Assert.Throws<InvalidDataException>(() => fixture.Compare());
        }
        else
        {
            VelesFixture.Verify(scenario.GetProperty("expected"), fixture.Compare(), label);
        }
    }

    [Theory(SkipUnless = nameof(HasArchive), Skip = "NEEDS_DATA: SIMULATOR_VELES_ARCHIVE")]
    [InlineData("xrp-long", 113, "2026-01-05T17:20:00Z")]
    [InlineData("xrp-short", 80, "2026-08-25T21:30:00Z")]
    [Trait("Profile", "Archive")]
    public void FrozenXrpComparisonsMatchPinnedReference(string name, int paired, string first)
    {
        string PathFor(string file) => Path.Combine(Archive!, file);
        var expected = TestFixtures.Read(Archive!, name + "/expected.json");
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(PathFor("manifest.json")));
        var files = manifest.RootElement.GetProperty("windows").GetProperty(name).GetProperty("files");
        var result = VelesFixture.ReadHistorical(PathFor(name), files).Compare();
        VelesFixture.Verify(expected, result, name);
        using var actual = VelesFixture.Serialize(result);
        var comparison = actual.RootElement.GetProperty("deals");
        Assert.Equal(paired, comparison.GetProperty("matching_entries").GetInt32());
        Assert.Equal(DateTimeOffset.Parse(first, CultureInfo.InvariantCulture),
            comparison.GetProperty("first_difference").GetProperty("at_utc").GetDateTimeOffset());
        Assert.Equal("NEEDS_DATA", actual.RootElement.GetProperty("minute_close_mpu").GetProperty("status").GetString());
    }

    [Fact]
    public void CapturesLiveTraceOnlyAtTheFirstDifferentMinute()
    {
        const long minute = PreparedReplay.MinuteMs;
        Candle[] prices = [new(0, 100, 100, 100, 100), new(minute, 100, 103, 100, 102),
            new(2 * minute, 100, 100, 100, 100)];
        var source = new ClosedSeries(prices.Select(price => new HistoryBar(price)));
        var candle = new SignalOperand(new(ClosedValueKind.Candle, 1));
        var entry = new SignalCondition(candle, SignalOperator.LessThan, new(new(ClosedValueKind.Constant) { Constant = 101 }));
        var exit = new SignalCondition(candle, SignalOperator.GreaterThan, new(new(ClosedValueKind.Constant) { Constant = 103 }));
        var strategy = new SignalStrategy(SignalScheduleMode.UnionCloses, new([[entry]])) { Exit = new([[exit]]) };
        var options = new ReplayOptions(100, 1, 0, 0, .01, Calculation: "Candle", NextOpen: false);
        var schedule = StrategySignalScheduler.Build(source, strategy, options, 0, 3 * minute);
        var input = schedule.PrepareReplay(prices, prices, new(.01m, .01, .01, 1));
        var report = ReplayEngine.RunReport(input);
        var trade = Assert.Single(report.Replay.Trades);
        Assert.Equal(2 * minute, trade.ExitMs);
        var journal = "entry_msk,exit_msk,reason,net_usdt,grid\n01.01.1970 03:01,01.01.1970 03:03,TP,1.00,1/1\n";
        var local = VelesLocalRun.FromReport("configured", report);
        var calls = new List<long>();
        var comparison = VelesComparison.Compare([local], null, journal, trace: stamp =>
        {
            calls.Add(stamp);
            return VelesLocalTrace.Capture(input, stamp, schedule);
        });
        Assert.Equal(2 * minute, Assert.Single(calls));
        using var json = VelesFixture.Serialize(comparison);
        var first = json.RootElement.GetProperty("deals").GetProperty("first_difference");
        Assert.Equal("captured", first.GetProperty("local_trace_status").GetString());
        var trace = first.GetProperty("local_trace");
        Assert.Equal(2 * minute, trace.GetProperty("time_ms").GetInt64());
        Assert.Contains(trace.GetProperty("executions").EnumerateArray(), item => item.GetProperty("kind").GetString() == "take");
        Assert.True(trace.GetProperty("signals").TryGetProperty("Entry", out _));

        using var noMinute = VelesFixture.Serialize(VelesComparison.Compare([local], null, journal, trace: _ => null));
        Assert.Equal("no_minute", noMinute.RootElement.GetProperty("deals").GetProperty("first_difference")
            .GetProperty("local_trace_status").GetString());
        Assert.Null(VelesLocalTrace.Capture(input, minute + 1));
    }

    [Fact]
    public void FundingAtNextOpenIsExcludedFromPreviousMinuteTrace()
    {
        const long minute = PreparedReplay.MinuteMs;
        Candle[] prices = [new(0, 100, 100, 100, 100), new(minute, 100, 100, 100, 100),
            new(2 * minute, 100, 100, 100, 100)];
        var input = new PreparedReplay(prices, prices, 0, 3 * minute, [0], new(.01m, .01, .01, 1),
            new(100, 1, 0, 0, .1), new Dictionary<long, double> { [minute] = .01 });
        var first = VelesLocalTrace.Capture(input, minute)!;
        var second = VelesLocalTrace.Capture(input, 2 * minute)!;
        Assert.Equal(0, first.State.Funding);
        Assert.DoesNotContain(first.Executions, item => item.Kind == "funding");
        Assert.Equal(-1, second.State.Funding);
        Assert.Equal(minute, Assert.Single(second.Executions, item => item.Kind == "funding").TimeMs);
    }

    [Fact]
    public void ConfirmedHalfUpUpdatesBothArtifactModes()
    {
        var fixture = StatisticsFixture.Read(TestFixtures.Case(TestFixtures.DirectoryFor("S02.11"),
            "fundingMasksCostLoss", id: "label"));
        var run = fixture.Run(fixture.Prepare());
        Assert.Equal(-.50, run.Report.Statistics.ClosedBalance.DisplayNetUsdt);
        var legacy = run with { Name = "legacy-control", Schedule = SignalScheduleMode.LegacyTriggerOnly };
        var synchronized = run with { Name = "synchronized" };
        var closed = Assert.Single(run.Report.Replay.Trades);
        string Moscow(long time) => DateTimeOffset.FromUnixTimeMilliseconds(time).ToOffset(TimeSpan.FromHours(3))
            .ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
        var journal = $"entry_msk,exit_msk,reason,net_usdt,grid\n{Moscow(closed.EntryMs)},{Moscow(closed.ExitMs)},TP,-0.51,1/1\n";
        var comparison = VelesComparison.Compare(
            [VelesLocalRun.FromReport(legacy.Name, legacy.Report), VelesLocalRun.FromReport(synchronized.Name, synchronized.Report)],
            null, journal);
        Assert.Equal(ClosedBalanceRounding.HalfUp, comparison!.BalanceRounding);
        var artifacts = ReplayArtifactWriter.Encode(fixture.Evidence, [legacy, synchronized], comparison);
        using var results = JsonDocument.Parse(artifacts["results.json"]);
        Assert.All(results.RootElement.GetProperty("results").EnumerateArray(), item =>
            Assert.Equal(-.51m, item.GetProperty("closed_net_ui_usdt").GetDecimal()));
        Assert.Equal("half_up", results.RootElement.GetProperty("comparison").GetProperty("closed_balance_rounding").GetString());
    }

    [Fact]
    public void EvidenceRejectsHashMismatchBeforeParsing()
    {
        Assert.Throws<InvalidDataException>(() => VelesEvidence.ReadVerified(Small("small.json"), new string('0', 64)));
        Assert.NotEmpty(VelesEvidence.ReadVerified(Small("small.json"), VelesFixture.Hash(Small("small.json"))));
    }
}
