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

internal sealed record VelesFixture(Func<VelesLocalRun[]> ReadRuns, VelesSummary? Summary, string? Journal, VelesComparisonOptions Options)
{
    internal static VelesFixture Read(JsonElement input)
    {
        var runs = input.GetProperty("runs").EnumerateArray().Select(run =>
            ReadLocal(run.GetProperty("result"), run.GetProperty("trades").EnumerateArray().Select(ReadTrade).ToArray(), false)).ToArray();
        return new(() => runs,
            input.GetProperty("summary").ValueKind == JsonValueKind.Null ? null : VelesEvidence.ReadSummary(input.GetProperty("summary").GetRawText()),
            input.GetProperty("journal").GetString(), input.TryGetProperty("rules", out var rules) ? ReadOptions(rules) : new());
    }

    internal static VelesFixture ReadHistorical(string directory, JsonElement files)
    {
        var raw = files.EnumerateObject().ToDictionary(item => item.Name,
            item => VelesEvidence.ReadVerified(Path.Combine(directory, item.Name), item.Value.GetProperty("sha256").GetString()!));
        using var snapshot = JsonDocument.Parse(raw["local.json"]);
        var saved = snapshot.RootElement;
        var runs = saved.GetProperty("results").EnumerateArray().Select(report =>
        {
            var name = report.GetProperty("name").GetString()!;
            return (Report: report.Clone(), Trades: ReadTrades(raw[name + "-trades.csv"]));
        }).ToArray();
        var config = saved.GetProperty("config");
        var execution = config.GetProperty("execution");
        var engine = config.GetProperty("engine");
        return new(() => runs.Select(run => ReadLocal(run.Report, run.Trades.Select(trade => trade.Materialize()).ToArray(), true)).ToArray(),
            VelesEvidence.ReadSummary(raw["summary.json"]), raw["journal.csv"], new(
            OptionalString(execution, "veles_calculation"), OptionalString(engine, "exit"),
            engine.TryGetProperty("first_order_offset", out var offset) && offset.GetDouble() != 0));
    }

    private static ClosedTrade ReadTrade(JsonElement row) => new(
        Stamp(row.GetProperty("entry_utc")), Stamp(row.GetProperty("exit_utc")), "LONG", row.GetProperty("exit_reason").GetString()!,
        row.GetProperty("filled").GetInt32(), 0, 0, 0, 0, row.TryGetProperty("fees", out var fees) ? fees.GetDouble() : 0, 0,
        row.GetProperty("net").GetDouble())
    {
        Funding = row.GetProperty("funding").GetDouble(),
    };

    private sealed record ArchiveTrade(string Entry, string Exit, string Reason, int Filled, double Fees, double Net, double Funding)
    {
        internal ClosedTrade Materialize() => new(Time(Entry), Time(Exit), "", Reason, Filled, 0, 0, 0, 0, Fees, 0, Net)
        {
            Funding = Funding,
        };

        private static long Time(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();
    }

    private static ArchiveTrade[] ReadTrades(string csv)
    {
        using var reader = new TextFieldParser(new StringReader(csv)) { TrimWhiteSpace = false, HasFieldsEnclosedInQuotes = true };
        reader.SetDelimiters(",");
        var header = reader.ReadFields() ?? throw new InvalidDataException("Archived local trade header missing.");
        var indices = header.Select((column, i) => (column, i)).ToDictionary(pair => pair.column, pair => pair.i);
        var result = new List<ArchiveTrade>();
        while (reader.ReadFields() is { } row)
        {
            double Number(string key) => double.Parse(row[indices[key]], CultureInfo.InvariantCulture);
            result.Add(new(row[indices["entry_utc"]], row[indices["exit_utc"]], row[indices["exit_reason"]],
                int.Parse(row[indices["filled"]], CultureInfo.InvariantCulture), Number("fees"), Number("net"), Number("funding")));
        }
        return result.ToArray();
    }

    private static VelesLocalRun ReadLocal(JsonElement report, ClosedTrade[] trades, bool historical)
    {
        double Read(string name) => report.GetProperty(name).GetDouble();
        var open = report.GetProperty("open_position");
        OpenPosition? position = open.ValueKind == JsonValueKind.Null ? null : new(Stamp(open.GetProperty("entry_utc")), 0, 0, 0)
        {
            FilledOrders = open.GetProperty("filled").GetInt32(),
        };
        var basis = report.TryGetProperty("minute_close_mpu_basis", out var source) ? new MinuteCloseMpuBasis(
            source.GetProperty("loss_usdt").GetString()!, source.GetProperty("position_notional_usdt").GetString()!) : null;
        var closed = historical ? trades.Sum(trade => trade.Net - trade.Funding) : Read("platform_closed_net");
        var fees = historical ? position is null ? 0 : Read("fees") - trades.Sum(trade => trade.EntryFee + trade.ExitFee) : Read("open_deal_fees_usdt");
        return new(report.GetProperty("name").GetString()!, Stamp(report.GetProperty("start")), Stamp(report.GetProperty("end")),
            trades, position, closed, historical ? closed - fees : Read("platform_header_net"), fees, Read("mpu"),
            report.TryGetProperty("minute_close_mpu_usdt", out var mpu) && mpu.ValueKind != JsonValueKind.Null ? mpu.GetDouble() : null,
            Read("equity_dd"), report.GetProperty("stop_exits").GetInt32(), Read("economic_net"), basis);
    }

    private static VelesComparisonOptions ReadOptions(JsonElement rules) =>
        new(OptionalString(rules, "calculation"), OptionalString(rules, "exit_kind"),
            rules.TryGetProperty("limit_entry", out var limit) && limit.GetBoolean(),
            Rounding(rules, "closed_balance_rounding"), Rounding(rules, "header_net_rounding"), Rounding(rules, "mpu_rounding"));

    private static VelesRounding RoundingValue(string? mode) => mode switch
    {
        null or "auto" => VelesRounding.Auto,
        "half_up" => VelesRounding.HalfUp,
        "truncate" => VelesRounding.Truncate,
        _ => throw new InvalidDataException(mode),
    };

    private static VelesRounding Rounding(JsonElement rules, string property) => RoundingValue(OptionalString(rules, property));

    private static string? OptionalString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var item) ? item.GetString() : null;

    private static long Stamp(JsonElement value) => DateTimeOffset.Parse(value.GetString()!, CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();

    internal VelesComparisonResult? Compare() => VelesComparison.Compare(ReadRuns(), Summary, Journal, Options);

    internal static JsonDocument Serialize(VelesComparisonResult? result) => JsonDocument.Parse(
        JsonSerializer.SerializeToUtf8Bytes(result?.Fields, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower }));

    internal static string Hash(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    internal static void VerifyManifest(Func<string, string> index, string[] paths)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(index("manifest.json")));
        var record = manifest.RootElement;
        Assert.Equal("0025a5d81e891234b09cf956e1665345ade254c2", record.GetProperty("referenceCommit").GetString());
        foreach (var relative in paths)
        {
            Assert.Equal(record.GetProperty("fixtureSha256").GetProperty(relative).GetString(), Hash(index(relative)));
        }
    }

    internal static void Verify(JsonElement expected, VelesComparisonResult? result, string label)
    {
        using var serialized = Serialize(result);
        Match(expected, serialized.RootElement, label);
    }

    internal static void Match(JsonElement expected, JsonElement actual, string field, double? absoluteTolerance = null)
    {
        Assert.True(expected.ValueKind == actual.ValueKind, $"{field}: expected {expected.ValueKind}, got {actual.ValueKind}");
        switch (actual.ValueKind)
        {
            case JsonValueKind.Object:
                var e = expected.EnumerateObject().ToDictionary(item => item.Name, item => item.Value);
                var a = actual.EnumerateObject().ToDictionary(item => item.Name, item => item.Value);
                Assert.True(e.Keys.ToHashSet().SetEquals(a.Keys),
                    $"{field}: missing [{string.Join(',', e.Keys.Except(a.Keys))}], extra [{string.Join(',', a.Keys.Except(e.Keys))}]");
                foreach (var (name, value) in e)
                {
                    Match(value, a[name], field + "." + name, absoluteTolerance);
                }

                break;
            case JsonValueKind.Array:
                Assert.Equal(expected.GetArrayLength(), actual.GetArrayLength());
                for (var i = 0; i < actual.GetArrayLength(); i++)
                {
                    Match(expected[i], actual[i], $"{field}[{i}]", absoluteTolerance);
                }

                break;
            case JsonValueKind.String:
                if (expected.TryGetDateTimeOffset(out var stamp))
                {
                    Assert.Equal(stamp, actual.GetDateTimeOffset());
                    if (field.EndsWith(".platform_entry", StringComparison.Ordinal) || field.EndsWith(".platform_exit", StringComparison.Ordinal)
                        || field.EndsWith(".platform_entry_fill", StringComparison.Ordinal) || field.Contains(".platform_entries_without_fill[", StringComparison.Ordinal))
                    {
                        Assert.Equal(TimeSpan.FromHours(3), actual.GetDateTimeOffset().Offset);
                    }
                }
                else
                {
                    Assert.True(expected.GetString() == actual.GetString(), $"{field}: {expected.GetString()} != {actual.GetString()}");
                }

                break;
            case JsonValueKind.Number:
                var valueA = actual.GetDouble();
                var valueE = expected.GetDouble();
                Assert.True(Math.Abs(valueA - valueE) <= (absoluteTolerance ?? Math.Max(1e-9, Math.Abs(valueE) * 1e-10)),
                    $"{field}: {valueE:R} != {valueA:R}");
                break;
            default:
                break;
        }
    }
}
