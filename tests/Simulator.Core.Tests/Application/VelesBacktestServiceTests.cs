using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualBasic.FileIO;
using Simulator.Application.Backtests;
using Simulator.Application.Research;
using Simulator.Application.Veles;
using Simulator.Core.Tests.Fixtures;
using Simulator.Core.Tests.Veles;
using Simulator.Core.Veles;
using Xunit;

namespace Simulator.Core.Tests.Application;

public sealed class VelesBacktestServiceTests : IDisposable
{
    private static string? Archive => Environment.GetEnvironmentVariable("SIMULATOR_VELES_WORKFLOWS");
    private readonly DirectoryInfo scratch = Directory.CreateTempSubdirectory("simulator-veles-");

    public static bool HasArchive => !string.IsNullOrWhiteSpace(Archive);

    [Theory]
    [InlineData("")]
    [InlineData("entry_msk,exit_msk")]
    public void HashVerifiedJournalWithoutRequiredHeaderCannotProduceReport(string csv)
    {
        var config = Path.Combine(TestFixtures.DirectoryFor("ConfigMigration"), "dotnet", "ada.json");
        var summary = Write("summary.json", """{"url":"https://example.com/veles","platform_results":{"closed_trades":1,"stop_exits":0}}""");
        var journal = Write("journal.csv", csv);
        var output = Path.Combine(scratch.FullName, "report");
        var error = Assert.Throws<InvalidDataException>(() => new VelesBacktestService().Run(config, summary, journal, output));
        Assert.Contains(journal.Path, error.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void VerifiedJournalWithHeaderCanDescribeZeroDeals()
    {
        var journal = Write("journal.csv", "entry_msk,exit_msk,reason,net_usdt,grid\n");
        Assert.Empty(VelesEvidence.ReadJournal(VelesEvidence.ReadVerifiedJournal(journal.Path, journal.Sha256)));
    }

    [Fact]
    public void VerifiedVelesDifferenceSavesTraceAndRejectsBadEvidence()
    {
        var config = Path.Combine(TestFixtures.DirectoryFor("ConfigMigration"), "dotnet", "ada.json");
        var request = BacktestConfigLoader.Load(config);
        var original = new BacktestService().Run(request);
        var trade = original.Report.Replay.Trades[0];
        static string Moscow(long milliseconds) => DateTimeOffset.FromUnixTimeMilliseconds(milliseconds)
            .ToOffset(TimeSpan.FromHours(3)).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
        var platformExit = trade.ExitMs - (trade.Reason == "TP" ? 2 : 1) * 60_000;
        if (platformExit <= trade.EntryMs)
        {
            platformExit = trade.ExitMs + 60_000;
        }

        var journal = Write("journal.csv", "entry_msk,exit_msk,reason,net_usdt,grid\n" +
            FormattableString.Invariant($"{Moscow(trade.EntryMs)},{Moscow(platformExit)},{trade.Reason},{trade.Net:F2},{trade.FilledOrders}/2\n"));
        var summary = Write("summary.json", """{"url":"https://example.com/veles","platform_results":{"closed_trades":1,"stop_exits":0}}""");
        var output = Path.Combine(scratch.FullName, "report");
        var service = new VelesBacktestService();
        Assert.Throws<FileNotFoundException>(() => service.Run(config, summary, journal with { Path = journal.Path + ".missing" }, output));
        Assert.Throws<InvalidDataException>(() => service.Run(config, summary with { Sha256 = new string('0', 64) }, journal, output));
        Assert.False(Directory.Exists(output));

        var result = service.Run(config, summary, journal, output);
        using var saved = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "results.json")));
        var report = saved.RootElement;
        var first = report.GetProperty("comparison").GetProperty("deals").GetProperty("first_difference");
        Assert.Equal("captured", first.GetProperty("local_trace_status").GetString());
        Assert.True(first.GetProperty("local_trace").GetProperty("signals").TryGetProperty("Entry", out _));
        Assert.Equal(first.GetProperty("at_utc").GetDateTimeOffset().ToUnixTimeMilliseconds(),
            first.GetProperty("local_trace").GetProperty("time_ms").GetInt64());
        Assert.Equal(journal.Sha256, report.GetProperty("source_sha256").GetProperty("veles_journal").GetString());
        Assert.Equal(original.Report.Replay.Trades.Count, result.Backtest.Report.Replay.Trades.Count);
        Assert.True(File.Exists(Path.Combine(output, "configured-trades.csv")));
    }

    [Theory(SkipUnless = nameof(HasArchive), Skip = "NEEDS_DATA: SIMULATOR_VELES_WORKFLOWS")]
    [InlineData("XRPUSDT-LONG-418c6afbdfbf", "ef4eccd7d6c89e9b4cf4689e081be6597cb2e37d51b810387d93063fd0b413e1",
        "6200b18168413f8e9a5a7da1f29d6dac61d4b69e98dffde61c0dfe7fbac7849b",
        "a3e122d0a392b0fd66fede5c6001c56b9a5143493523b5124ed1b647a04aa2cb", "configured", VelesRounding.HalfUp, 114)]
    [InlineData("XRPUSDT-SHORT-55df830bda27", "60c337e250c3b5ec0eb5e8d88b75913f6a9df921ba67196561ccf3b6e2c21fea",
        "ebb520e7a04a55098f4ab6a2db977597439f00ae4f46cf0aa1d2bebad6117c35",
        "fccefc98da30a64ed8cbbcdd8079f3f4b51c4a362a948fbaf1edaa305aee7dbc", "synchronized", VelesRounding.Auto, 80)]
    [Trait("Profile", "Archive")]
    public void OriginalXrpReportsMatchPinnedReference(string id, string configSha, string summarySha, string journalSha,
        string run, VelesRounding mpuRounding, int pairs)
    {
        var archive = Path.Combine(Archive!, id);
        var files = JsonNode.Parse(File.ReadAllText(Path.Combine(archive, "inputs.json")))!;
        var config = Path.GetFullPath(files["dotnet"]!.GetValue<string>(), archive);
        Assert.Equal(configSha, VelesFixture.Hash(config));
        var summary = new VerifiedResearchFile(Path.GetFullPath(files["reference"]!["path"]!.GetValue<string>(), archive), summarySha);
        var journal = new VerifiedResearchFile(Path.GetFullPath(files["journal"]!["path"]!.GetValue<string>(), archive), journalSha);
        var saveTo = Environment.GetEnvironmentVariable("SIMULATOR_VELES_WORKFLOWS_REPORTS") ?? scratch.FullName;
        var output = Path.Combine(saveTo, id);
        var reference = Path.Combine(archive, "reference");
        var result = new VelesBacktestService().Run(config, summary, journal, output, mpuRounding: mpuRounding);
        Assert.Equal("XRPUSDT", result.Backtest.Symbol);
        Assert.Equal(files["window"]!["start_ms"]!.GetValue<long>(), result.Backtest.Report.StartMs);
        Assert.Equal(files["window"]!["end_ms"]!.GetValue<long>(), result.Backtest.Report.EndMs);
        Assert.Equal(files["calculation"]!.GetValue<string>(), result.Backtest.Report.Options.Calculation);
        MatchCsv(Path.Combine(reference, run + "-trades.csv"), Path.Combine(output, "configured-trades.csv"));
        MatchCsv(Path.Combine(reference, run + "-equity.csv"), Path.Combine(output, "configured-equity.csv"));
        using var expected = ReadJson(reference, "results.json");
        using var actual = ReadJson(output, "results.json");
        using var expectedSignals = ReadJson(reference, run + "-signals.json");
        using var actualSignals = ReadJson(output, "configured-signals.json");
        VelesFixture.Match(expectedSignals.RootElement, actualSignals.RootElement, id + ".entry_signals");
        Assert.Equal(configSha, actual.RootElement.GetProperty("config_sha256").GetString());
        var comparison = expected.RootElement.GetProperty("comparison");
        var savedComparison = actual.RootElement.GetProperty("comparison");
        Assert.Equal(pairs, savedComparison.GetProperty("deals").GetProperty("matching_entries").GetInt32());
        Assert.Equal(pairs, savedComparison.GetProperty("deals").GetProperty("matching_exit_times").GetInt32());
        MatchComparison(comparison, savedComparison);
    }

    public void Dispose() => scratch.Delete(recursive: true);

    private static void MatchComparison(JsonElement expected, JsonElement actual)
    {
        foreach (var field in expected.EnumerateObject())
        {
            var saved = actual.GetProperty(field.Name);
            if (field.Name == "local")
            {
                var main = field.Value.EnumerateArray().Last();
                var local = Assert.Single(saved.EnumerateArray());
                foreach (var value in local.EnumerateObject())
                {
                    if (value.Name != "name")
                    {
                        VelesFixture.Match(main.GetProperty(value.Name), value.Value, "local." + value.Name, 1e-9);
                    }
                }
            }
            else if (field.Name == "deals")
            {
                foreach (var value in field.Value.EnumerateObject())
                {
                    if (value.Name != "note")
                    {
                        VelesFixture.Match(value.Value, saved.GetProperty(value.Name), "deals." + value.Name, 1e-9);
                    }
                }
            }
            else
            {
                VelesFixture.Match(field.Value, saved, "comparison." + field.Name, 1e-9);
            }
        }
    }

    private static void MatchCsv(string expectedPath, string actualPath)
    {
        using var expected = new TextFieldParser(expectedPath);
        using var actual = new TextFieldParser(actualPath);
        expected.SetDelimiters(",");
        actual.SetDelimiters(",");
        var fields = expected.ReadFields()!;
        Assert.Equal(fields, actual.ReadFields());
        var line = 1;
        while (expected.ReadFields() is { } row)
        {
            var other = actual.ReadFields();
            Assert.NotNull(other);
            Assert.Equal(row.Length, other.Length);
            for (var i = 0; i < row.Length; i++)
            {
                var label = $"{Path.GetFileName(expectedPath)}:{line}:{fields[i]}";
                if (fields[i].EndsWith("utc", StringComparison.Ordinal))
                {
                    Assert.Equal(DateTimeOffset.Parse(row[i], CultureInfo.InvariantCulture), DateTimeOffset.Parse(other[i], CultureInfo.InvariantCulture));
                }
                else if (double.TryParse(row[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                {
                    Assert.True(Math.Abs(number - double.Parse(other[i], CultureInfo.InvariantCulture)) <= 1e-9,
                        $"{label}: {row[i]} != {other[i]}");
                }
                else
                {
                    Assert.True(row[i] == other[i], $"{label}: {row[i]} != {other[i]}");
                }
            }
            line++;
        }
        Assert.Null(actual.ReadFields());
    }

    private static JsonDocument ReadJson(string directory, string name) =>
        JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, name)));

    private VerifiedResearchFile Write(string name, string content)
    {
        var path = Path.Combine(scratch.FullName, name);
        File.WriteAllText(path, content);
        return new(path, VelesFixture.Hash(path));
    }
}
