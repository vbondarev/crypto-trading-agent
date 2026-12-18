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
using Simulator.Core.Tests.History;
using Simulator.Core.Tests.Signals;
using Xunit;

namespace Simulator.Core.Tests.Replay;

public sealed class ReplayStatisticsTests
{
    private static string? Archive => Environment.GetEnvironmentVariable("SIMULATOR_STATISTICS_ARCHIVE");
    public static bool HasArchive => !string.IsNullOrWhiteSpace(Archive);

    public static TheoryData<string> SyntheticCases() =>
        TestFixtures.Names(TestFixtures.DirectoryFor("S02.11"), id: "label");

    [Theory]
    [MemberData(nameof(SyntheticCases))]
    public void SyntheticStatisticsExportsAndCallbacksMatchReference(string label)
    {
        var fixture = SmallCase(label);
        var report = fixture.Verify().Report;
        var statistics = report.Statistics;
        switch (label)
        {
            case "month-cap":
                Assert.Equal(2.4, statistics.ServiceFee);
                Assert.Equal(4, statistics.Wins);
                Assert.Null(statistics.ProfitFactor);
                break;
            case "short-full-basis-at-break-even":
                Assert.Equal("BREAK_EVEN", Assert.Single(report.Replay.Trades).Reason);
                Assert.Equal(.009999m, decimal.Parse(statistics.MinuteCloseBasis!.LossUsdt, CultureInfo.InvariantCulture));
                Assert.Equal(98.9901m, decimal.Parse(statistics.MinuteCloseBasis.PositionNotionalUsdt, CultureInfo.InvariantCulture));
                break;
            case "empty":
                Assert.Equal(new MinuteCloseMpuBasis("0", "0"), statistics.MinuteCloseBasis);
                break;
            case "fundingMasksCostLoss":
            case "fundingMasksCostLoss-half-up":
                Assert.Equal(label.EndsWith("half-up", StringComparison.Ordinal) ? -.51 : -.50, statistics.ClosedBalance.DisplayNetUsdt);
                Assert.Equal(1, statistics.Wins);
                Assert.Equal(0, statistics.ProfitFactor);
                break;
        }
    }

    private static StatisticsFixture SmallCase(string label) =>
        StatisticsFixture.Read(TestFixtures.Case(TestFixtures.DirectoryFor("S02.11"), label, id: "label"));

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    [InlineData(4, 4)]
    public void ServiceFeeUsesPositivePricePnlAndCapsEachUtcMonth(int count, double expectedFee)
    {
        var input = SmallCase("month-cap").Source.Prepare();
        var collector = new ReplayStatisticsCollector(input.Instrument, 0, 1, trackReferenceMpu: false);
        var february = new DateTimeOffset(2025, 2, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        ClosedTrade Trade(long exit, double gross, double fees, double funding) =>
            new(exit - 60_000, exit, "LONG", "TP", 1, 100, 100 + gross, 1, gross, fees, 0,
                gross - fees + funding) { Funding = funding };
        ClosedTrade[] all =
        [
            Trade(february - 180_000, 10, 12, 0),
            Trade(february - 120_000, -5, 0, 6),
            Trade(february - 60_000, 20, 0, 0),
            Trade(february, 5, 0, 0),
        ];
        var trades = all[..count];
        foreach (var trade in trades)
        {
            collector.OnClose(trade.EntryPrice * trade.Quantity, trade.EntryFee + trade.ExitFee);
        }

        var open = new OpenPosition(february, 100, 1, 30) { RealizedPartialNet = 10 };
        var realized = trades.Sum(trade => trade.Net);
        var replay = new SeriesResult("LONG", trades, [], open, 12, realized, realized + open.Net,
            [new(february + 60_000, realized + open.Net, realized, 1, 130)], 0, 0);

        var statistics = collector.Complete(input, replay, new(3, .2)).Statistics;

        Assert.Equal(expectedFee, statistics.ServiceFee, 10);
        Assert.Equal(replay.TotalNet - expectedFee, statistics.EconomicNet, 10);
    }

    [Fact]
    public void ReferencedReplayIsReadAsAFreshSnapshot()
    {
        var scenarios = TestFixtures.Read(TestFixtures.DirectoryFor("S02.11"), "small.json");
        var references = scenarios.EnumerateArray().Where(row => row.GetProperty("input").TryGetProperty("rawRef", out _)).ToArray();
        Assert.Equal(10, references.Length);
        Assert.All(references, row => Assert.False(row.GetProperty("input").TryGetProperty("raw", out _)));
        var first = SmallCase("retry-add").Source;
        var second = SmallCase("retry-add").Source;
        var price = second.Trade[0];
        first.Trade[0] = default;
        Assert.Equal(price, SmallCase("retry-add").Source.Trade[0]);
        Assert.Equal(price, second.Trade[0]);
    }

    [Fact]
    public void RepeatFileExportTruncatesEmptyTradeLedger()
    {
        var combined = new[] { SmallCase("month-cap"), SmallCase("empty") };
        var root = Path.Combine(Path.GetTempPath(), "s0211-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var fixture in combined)
            {
                var run = fixture.Run(fixture.Prepare());
                ReplayArtifactWriter.Write(root, fixture.Evidence, [run]);
                fixture.CompareArtifacts(Directory.EnumerateFiles(root).ToDictionary(
                    file => Path.GetFileName(file)!, File.ReadAllBytes));
            }
            Assert.Empty(File.ReadAllBytes(Path.Combine(root, "configured-trades.csv")));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact(SkipUnless = nameof(HasArchive), Skip = "NEEDS_DATA: SIMULATOR_STATISTICS_ARCHIVE")]
    [Trait("Profile", "Archive")]
    public void BothSolUsdtReportsMatchReferenceAndCanBeExportedTogether()
    {
        string PathFor(string file) => Path.Combine(Archive!, file);
        VerifyManifest(PathFor, ["synchronized.json", "legacy-control.json"]);
        var historyRoot = Environment.GetEnvironmentVariable("SIMULATOR_HISTORY_ARCHIVE")
            ?? throw new InvalidDataException("NEEDS_DATA: SIMULATOR_HISTORY_ARCHIVE");
        var history = new HistoryFixture(Path.Combine(historyRoot, "full.json")).Load().Window;
        var fixtures = new[] { StatisticsFixture.Read(PathFor("legacy-control.json")), StatisticsFixture.Read(PathFor("synchronized.json")) };
        var runs = new List<ReplayArtifactRun>();
        foreach (var fixture in fixtures)
        {
            Assert.Equal(history.ExecutionTrade, fixture.Source.Trade);
            Assert.Equal(history.ExecutionMark, fixture.Source.Mark);
            Assert.Equal(history.Trade, fixture.Scheduled!.Rows);
            runs.Add(fixture.Verify());
            Assert.Equal(history.Coverage, runs[^1].FundingCoverage);
        }
        var artifacts = ReplayArtifactWriter.Encode(fixtures[1].Evidence, runs);
        Assert.Equal(7, artifacts.Count);
        using var summary = JsonDocument.Parse(artifacts["results.json"]);
        Assert.Equal(new[] { "legacy-control", "synchronized" },
            summary.RootElement.GetProperty("results").EnumerateArray().Select(result => result.GetProperty("name").GetString()));
    }

    private static void VerifyManifest(Func<string, string> path, string[] files)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path("manifest.json")));
        Assert.Equal("0025a5d81e891234b09cf956e1665345ade254c2", document.RootElement.GetProperty("referenceCommit").GetString());
        var hashes = document.RootElement.GetProperty("fixtureSha256");
        foreach (var file in files)
        {
            Assert.Equal(hashes.GetProperty(file).GetString(), StatisticsFixture.Hash(path(file)));
        }
    }
}
