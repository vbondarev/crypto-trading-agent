using System.Text.Json;
using System.Text.Json.Nodes;
using Simulator.Application.Backtests;
using Simulator.Core.Indicators;
using Simulator.Core.Replay;
using Simulator.Core.Signals;
using Simulator.Core.Tests.Fixtures;
using Xunit;

namespace Simulator.Core.Tests.Application;

public sealed partial class LandingReplayTests
{
    [Fact]
    public void BacktestServiceReproducesShortAdaFromSyntheticFixture()
    {
        var directory = TestFixtures.DirectoryFor("Landing");
        var fixture = ReadFixture(directory, ShortName + ".json");
        var archive = ReadFixture(directory, "history.json");
        var request = ShortAdaRequest(directory, fixture.GetProperty("config"));
        List<GridEvent> events = [];
        var result = new BacktestService().Run(request, gridEvent =>
        {
            if (gridEvent.Kind is "fill" or "exit" or "take" || gridEvent is { Kind: "limit", Decision: "pull_up" })
            {
                events.Add(gridEvent);
            }
        });

        Assert.Equal("ADAUSDT", result.Symbol);
        Assert.Equal(request.Start, result.StartUtc);
        Assert.Equal(request.End, result.EndUtc);
        Assert.Equal(TimeSpan.Zero, result.StartUtc.Offset);
        Assert.Equal(TimeSpan.Zero, result.EndUtc.Offset);
        Assert.Equal(request.Strategy, result.Strategy);
        Assert.Equivalent(request.Options, result.Report.Options, strict: true);

        var data = archive.GetProperty("data");
        var inputFiles = new[] { data.GetProperty("instrument") }
            .Concat(data.GetProperty("trade").EnumerateArray())
            .Concat(data.GetProperty("mark").EnumerateArray())
            .Concat(data.GetProperty("funding").EnumerateArray());
        var expectedHashes = inputFiles.ToDictionary(file => Text(file, "path"), file => Text(file, "sha256"));
        Assert.Equal(expectedHashes.OrderBy(pair => pair.Key), result.InputSha256.OrderBy(pair => pair.Key));

        var expected = fixture.GetProperty("expected");
        var report = result.Report;
        SameSeries(expected.GetProperty("signals").EnumerateArray().Select(value => value.GetInt64()).ToArray(),
            report.EntrySignals, ShortName + " entry signals");
        VerifyExpected(ShortName, expected, report, events, basis: null, instrument: report.Instrument);
    }

    [Fact]
    public void BacktestServiceUsesManifestMinuteStartForSubwindow()
    {
        var path = Path.Combine(TestFixtures.DirectoryFor("S02.02"), "inner.json");
        var shiftedClose = new SignalOperand(new(ClosedValueKind.Candle, 1), Shift: 2);
        var threshold = new SignalOperand(new(ClosedValueKind.Constant) { Constant = 100 });
        var strategy = new SignalStrategy(SignalScheduleMode.UnionCloses,
            new([[new(shiftedClose, SignalOperator.GreaterThan, threshold)]]))
        {
            Exit = new([[new(shiftedClose, SignalOperator.LessThan, threshold)]]),
        };
        var request = new BacktestRequest(path, "TESTUSDT", Utc(180_000), Utc(300_000),
            new(100, 1, 0, 0, 0.01), strategy);

        var result = new BacktestService().Run(request);

        Assert.Equal(request.Start, result.StartUtc);
        Assert.Equal(request.End, result.EndUtc);
        // Для сдвинутого значения в 180000 нужна свеча в 0, которую исключает minute_start_ms.
        Assert.Equal(new long[] { 240_000, 300_000 }, result.Report.EntrySignals);
    }

    [Fact]
    public void BacktestServiceRejectsDifferentMarket()
    {
        var request = ShortAdaRequest() with { Symbol = "SUIUSDT" };

        var error = Assert.Throws<InvalidDataException>(() => new BacktestService().Run(request));

        Assert.Contains("history.json", error.Message);
        Assert.Contains("SUIUSDT", error.Message);
        Assert.Contains("ADAUSDT", error.Message);
    }

    [Fact]
    public void BacktestServiceRejectsWindowOutsideManifest()
    {
        var request = ShortAdaRequest();
        request = request with { Start = request.Start.AddMinutes(-1) };

        var error = Assert.Throws<InvalidDataException>(() => new BacktestService().Run(request));

        Assert.Contains("history.json", error.Message);
        Assert.Contains("outside archive window", error.Message);
    }

    [Fact]
    public void BacktestServiceReportsArchivePathForOutOfRangeUnixTimestamp()
    {
        var request = ShortAdaRequest();
        var directory = Directory.CreateTempSubdirectory("simulator-backtest-");
        try
        {
            var archive = JsonNode.Parse(File.ReadAllText(request.ManifestPath))!;
            archive["period"]!["start_ms"] = request.Start.AddMinutes(1).ToUnixTimeMilliseconds();
            archive["period"]!["end_ms"] = long.MaxValue;
            var manifestPath = Path.Combine(directory.FullName, "history.json");
            File.WriteAllText(manifestPath, archive.ToJsonString());

            var error = Assert.Throws<InvalidDataException>(() =>
                new BacktestService().Run(request with { ManifestPath = manifestPath }));

            Assert.Contains(manifestPath, error.Message);
            Assert.Contains("outside archive window", error.Message);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void BacktestServiceRejectsSubMillisecondBoundary()
    {
        var request = ShortAdaRequest();
        request = request with { Start = request.Start.AddTicks(1) };

        var error = Assert.Throws<ArgumentException>(() => new BacktestService().Run(request));

        Assert.Contains("UTC minute boundaries", error.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BacktestServiceRejectsMissingOrChangedHistoryFile(bool missing)
    {
        var fixtureDirectory = TestFixtures.DirectoryFor("Landing");
        var request = ShortAdaRequest();
        var directory = Directory.CreateTempSubdirectory("simulator-backtest-");
        try
        {
            foreach (var name in new[] { "history.json", "instrument.json", "mark.json", "funding.json", "trade.json" })
            {
                File.Copy(Path.Combine(fixtureDirectory, name), Path.Combine(directory.FullName, name));
            }

            request = request with { ManifestPath = Path.Combine(directory.FullName, "history.json") };
            var tradePath = Path.Combine(directory.FullName, "trade.json");
            var service = new BacktestService();
            if (missing)
            {
                File.Delete(tradePath);
                var error = Assert.Throws<FileNotFoundException>(() => service.Run(request));
                Assert.Equal(tradePath, error.FileName);
            }
            else
            {
                File.AppendAllText(tradePath, " ");
                var error = Assert.Throws<InvalidDataException>(() => service.Run(request));
                Assert.Contains("trade.json: SHA-256 mismatch", error.Message);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static BacktestRequest ShortAdaRequest()
    {
        var directory = TestFixtures.DirectoryFor("Landing");
        return ShortAdaRequest(directory, ReadFixture(directory, ShortName + ".json").GetProperty("config"));
    }

    private static BacktestRequest ShortAdaRequest(string directory, JsonElement config)
    {
        var period = config.GetProperty("period");
        var (options, strategy) = Configuration(config);
        return new(Path.Combine(directory, "history.json"), Text(config.GetProperty("market"), "symbol"),
            Utc(period.GetProperty("start_ms").GetInt64()), Utc(period.GetProperty("end_ms").GetInt64()), options, strategy);
    }
}
