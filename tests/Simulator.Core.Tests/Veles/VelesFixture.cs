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

internal sealed partial record VelesFixture(Func<VelesLocalRun[]> ReadRuns, VelesSummary? Summary, string? Journal, VelesComparisonOptions Options)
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
