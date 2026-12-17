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

internal sealed record StatisticsFixture(string Name, string? Label, MoneyFixture Source, SignalScheduleFixture? Scheduled,
    ReplayReportOptions Options, int? FundingInterval, ReplayArtifactEvidence Evidence, JsonElement Engine,
    Dictionary<string, string> Expected, double[][] MinuteCallback)
{
    internal static string Hash(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    private static IReadOnlyDictionary<string, string> SourceHashes()
    {
        var path = new DirectoryInfo(AppContext.BaseDirectory);
        while (path is not null && !File.Exists(Path.Combine(path.FullName, "Simulator.slnx")))
        {
            path = path.Parent;
        }

        var directory = Path.Combine(path?.FullName ?? throw new DirectoryNotFoundException("Missing Simulator.slnx"),
            "src", "Simulator.Core");
        return Directory.GetFiles(directory, "*.cs").Select(file => (Name: Path.GetFileName(file), Sha: Hash(file)))
            .OrderBy(item => item.Name, StringComparer.Ordinal).ToDictionary(item => item.Name, item => item.Sha);
    }

    internal static StatisticsFixture Read(string file)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
        return Read(doc.RootElement);
    }

    internal static StatisticsFixture Read(JsonElement value)
    {
        var input = value.GetProperty("input");
        var schedule = input.TryGetProperty("scheduled", out var scenario) ? SignalScheduleFixture.Read(scenario) : null;
        var source = schedule?.Replay ?? MoneyFixture.Read(RawInput(input));
        var reportConfig = input.GetProperty("reportConfig");
        var model = reportConfig.GetProperty("service_fee_model");
        var basis = reportConfig.TryGetProperty("reference", out var reference);
        var rounding = basis && reference.GetProperty("closed_balance_rounding").GetString() == "half_up"
            ? ClosedBalanceRounding.HalfUp : ClosedBalanceRounding.Truncate;
        var evidence = value.GetProperty("evidence");
        return new(input.GetProperty("name").GetString()!,
            value.TryGetProperty("label", out var label) ? label.GetString() : null, source, schedule,
            new(model.GetProperty("monthly_cap_usdt").GetDouble(), model.GetProperty("positive_gross_share").GetDouble(), rounding, basis),
            input.GetProperty("fundingInterval").Deserialize<int?>(),
            new(evidence.GetProperty("config").Clone(), evidence.GetProperty("config_sha256").GetString()!,
                SourceHashes(), evidence.GetProperty("inputs_sha256").Deserialize<Dictionary<string, string>>()!,
                evidence.GetProperty("limitations").Deserialize<string[]>()!),
            value.GetProperty("engine").Clone(), value.GetProperty("expected").Deserialize<Dictionary<string, string>>()!,
            value.GetProperty("minuteCallback").Deserialize<double[][]>()!);
    }

    private static JsonElement RawInput(JsonElement input)
    {
        if (input.TryGetProperty("raw", out var raw))
        {
            return raw;
        }

        var reference = input.GetProperty("rawRef");
        var stage = reference.GetProperty("stage").GetString();
        if (stage is not ("S02.05" or "S02.06"))
        {
            throw new InvalidDataException($"Unsupported replay fixture stage {stage}.");
        }

        return TestFixtures.Case(TestFixtures.DirectoryFor(stage), reference.GetProperty("name").GetString()!)
            .GetProperty("input");
    }

    internal ClosedSeries? Prepare()
    {
        if (Scheduled is not { } fixture)
        {
            return null;
        }

        var source = fixture.Prepare();
        var strategy = fixture.Strategy;
        foreach (var rule in new[] { strategy.Entry, strategy.Exit, strategy.Add, strategy.Stop })
        {
            if (rule is null)
            {
                continue;
            }

            foreach (var filter in rule.Groups.SelectMany(group => group))
            {
                if (filter.Left.Spec.Kind != ClosedValueKind.Constant)
                {
                    source.GetSeries(filter.Left.Spec);
                }

                if (filter.Right.Spec.Kind != ClosedValueKind.Constant)
                {
                    source.GetSeries(filter.Right.Spec);
                }
            }
        }
        return source;
    }

    internal ReplayArtifactRun Run(ClosedSeries? warmed, Action<MinuteState>? onMinute = null)
    {
        var schedule = warmed is null ? null : Scheduled!.Schedule(warmed);
        var input = schedule?.PrepareReplay(Source.Trade, Source.Mark, Source.Instrument, Source.Funding) ?? Source.Prepare();
        return new(Name, Scheduled?.EntryOverride ?? Scheduled?.Strategy.Mode ?? SignalScheduleMode.UnionCloses,
            ReplayEngine.RunReport(input, Options, onMinute), Engine,
            schedule?.Stages.ToDictionary(pair => pair.Key, pair => pair.Value.Coverage) ?? [],
            HistoricalData.MeasureFundingCoverage(Source.Funding.Keys, FundingInterval, Source.Start, Source.End));
    }

    internal ReplayArtifactRun Verify()
    {
        var observed = new List<MinuteState>();
        var report = Run(Prepare(), observed.Add);
        Assert.Equal(MinuteCallback.Length, observed.Count);
        for (var i = 0; i < observed.Count; i++)
        {
            var reference = MinuteCallback[i];
            var point = observed[i];
            Assert.Equal((long)reference[0], point.TimeMs);
            Approx(reference[1], point.Equity, $"{Label ?? Name}.minute[{i}].equity");
            Approx(reference[2], point.Realized, $"{Label ?? Name}.minute[{i}].realized");
            Approx(reference[3], point.Quantity, $"{Label ?? Name}.minute[{i}].quantity");
            Approx(reference[4], point.MarkPrice, $"{Label ?? Name}.minute[{i}].mark");
        }
        Assert.Equal(report.Report.Replay.Minutes, observed);
        CompareArtifacts(ReplayArtifactWriter.Encode(Evidence, [report]));
        return report;
    }

    internal void CompareArtifacts(IReadOnlyDictionary<string, byte[]> files)
    {
        Assert.Equal(Expected.Keys.Order(), files.Keys.Order());
        foreach (var (name, expected) in Expected)
        {
            var actual = Encoding.UTF8.GetString(files[name]);
            if (name.EndsWith(".csv", StringComparison.Ordinal))
            {
                CompareCsv(expected, actual, $"{Label ?? Name}/{name}");
            }
            else
            {
                using var a = JsonDocument.Parse(actual);
                using var e = JsonDocument.Parse(expected);
                CompareJson(e.RootElement, a.RootElement, $"{Label ?? Name}/{name}");
            }
        }
    }

    private void CompareCsv(string expected, string actual, string path)
    {
        static TextFieldParser Parse(string text)
        {
            var parser = new TextFieldParser(new StringReader(text)) { TrimWhiteSpace = false, HasFieldsEnclosedInQuotes = true };
            parser.SetDelimiters(",");
            return parser;
        }

        if (expected.Length == 0)
        {
            Assert.Empty(actual);
            return;
        }
        using var e = Parse(expected);
        using var a = Parse(actual);
        var columns = e.ReadFields()!;
        Assert.Equal(columns, a.ReadFields());
        var row = 0;
        while (!e.EndOfData)
        {
            Assert.False(a.EndOfData, $"{path} missing row {row}");
            var expectedFields = e.ReadFields()!;
            var actualFields = a.ReadFields()!;
            Assert.Equal(expectedFields.Length, actualFields.Length);
            for (var i = 0; i < columns.Length; i++)
            {
                var field = $"{path}:{row}:{columns[i]}";
                if (columns[i] == "exit_fills")
                {
                    using var expectedLegs = JsonDocument.Parse(expectedFields[i].Replace('\'', '"'));
                    using var actualLegs = JsonDocument.Parse(actualFields[i].Replace('\'', '"'));
                    CompareJson(expectedLegs.RootElement, actualLegs.RootElement, field);
                }
                else if (columns[i] is not ("entry_utc" or "exit_utc" or "utc" or "exit_reason" or "filled"))
                {
                    Approx(double.Parse(expectedFields[i], CultureInfo.InvariantCulture),
                        double.Parse(actualFields[i], CultureInfo.InvariantCulture), field);
                }
                else
                {
                    Assert.True(expectedFields[i] == actualFields[i], $"{field}: {expectedFields[i]} != {actualFields[i]}");
                }
            }
            row++;
        }
        Assert.True(a.EndOfData, $"{path} extra rows");
    }

    private void CompareJson(JsonElement expected, JsonElement actual, string path)
    {
        Assert.True(expected.ValueKind == actual.ValueKind, $"{path}: expected {expected.ValueKind}, got {actual.ValueKind}");
        switch (expected.ValueKind)
        {
            case JsonValueKind.Object:
                if (path.EndsWith("/results.json.source_sha256", StringComparison.Ordinal))
                {
                    Assert.NotEmpty(expected.EnumerateObject());
                    Assert.Equal(SourceHashes().OrderBy(item => item.Key), actual.Deserialize<Dictionary<string, string>>()!.OrderBy(item => item.Key));
                    return;
                }
                var e = expected.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
                var a = actual.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
                Assert.True(e.Keys.SequenceEqual(a.Keys), $"{path}: expected keys [{string.Join(',', e.Keys)}], got [{string.Join(',', a.Keys)}]");
                foreach (var (key, value) in e)
                {
                    CompareJson(value, a[key], path + "." + key);
                }

                break;
            case JsonValueKind.Array:
                Assert.Equal(expected.GetArrayLength(), actual.GetArrayLength());
                for (var i = 0; i < expected.GetArrayLength(); i++)
                {
                    CompareJson(expected[i], actual[i], $"{path}[{i}]");
                }

                break;
            case JsonValueKind.Number:
                if (expected.TryGetInt64(out var count) && actual.TryGetInt64(out var observed))
                {
                    Assert.True(count == observed, $"{path}: {count} != {observed}");
                }
                else if (path.EndsWith("_ui_usdt", StringComparison.Ordinal))
                {
                    Assert.Equal(expected.GetDecimal(), actual.GetDecimal());
                }
                else
                {
                    Approx(expected.GetDouble(), actual.GetDouble(), path);
                }

                break;
            case JsonValueKind.String:
                if (path.Contains(".minute_close_mpu_basis.", StringComparison.Ordinal))
                {
                    Assert.Equal(decimal.Parse(expected.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture),
                        decimal.Parse(actual.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture));
                }
                else
                {
                    Assert.True(expected.GetString() == actual.GetString(), $"{path}: {expected.GetString()} != {actual.GetString()}");
                }

                break;
            default:
                break;
        }
    }

    private static void Approx(double expected, double actual, string path) =>
        Assert.True(Math.Abs(actual - expected) <= Math.Max(1e-9, Math.Abs(expected) * 1e-10),
            $"{path}: expected {expected:R}, got {actual:R}");
}
