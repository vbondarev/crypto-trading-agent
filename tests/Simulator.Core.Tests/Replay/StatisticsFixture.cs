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
