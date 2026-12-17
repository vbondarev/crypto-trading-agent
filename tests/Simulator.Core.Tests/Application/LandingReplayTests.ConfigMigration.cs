using System.Text.Json.Nodes;
using Simulator.Application.Backtests;
using Simulator.Core.Replay;
using Simulator.Core.Tests.Fixtures;
using Xunit;

namespace Simulator.Core.Tests.Application;

public sealed partial class LandingReplayTests
{
    [Fact]
    public void MigratedAdaConfigMatchesSyntheticFixture()
    {
        var request = BacktestConfigLoader.Load(MigratedConfigPath("ada"));
        var directory = TestFixtures.DirectoryFor("Landing");
        var fixture = ReadFixture(directory, ShortName + ".json");
        var expected = fixture.GetProperty("expected");
        var original = ShortAdaRequest(directory, fixture.GetProperty("config"));
        List<GridEvent> events = [];
        var result = new BacktestService().Run(request, gridEvent =>
        {
            if (gridEvent.Kind is "fill" or "exit" or "take" || gridEvent is { Kind: "limit", Decision: "pull_up" })
            {
                events.Add(gridEvent);
            }
        });

        Assert.Equal(original.Symbol, result.Symbol);
        Assert.Equal(original.Start, result.StartUtc);
        Assert.Equal(original.End, result.EndUtc);
        Assert.Equivalent(original.Options, result.Report.Options, strict: true);
        Assert.Equivalent(original.Strategy, result.Strategy, strict: true);

        var manifest = new HistoricalReplayManifest(original.ManifestPath);
        var originalFiles = manifest.Sources.ToDictionary(
            input => Path.GetFullPath(Path.Combine(directory, input.Key)), input => input.Value);
        var migratedFiles = result.InputSha256.ToDictionary(
            input => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(request.ManifestPath)!, input.Key)),
            input => input.Value);
        Assert.Equal(originalFiles.OrderBy(input => input.Key), migratedFiles.OrderBy(input => input.Key));

        var report = result.Report;
        SameSeries(expected.GetProperty("signals").EnumerateArray().Select(value => value.GetInt64()).ToArray(),
            report.EntrySignals, ShortName + " migrated entry signals");
        VerifyExpected(ShortName, expected, report, events, basis: null, instrument: report.Instrument);
    }

    [Theory]
    [InlineData("signal-null", null)]
    [InlineData("signal-zero", 0d)]
    public void MigratedSignalTakeConfigKeepsNullableThreshold(string name, double? expected)
    {
        var request = BacktestConfigLoader.Load(MigratedConfigPath(name));

        Assert.Equal("signal", request.Options.Exit);
        Assert.Equal(expected, request.Options.SignalTakeThreshold);
    }

    [Theory]
    [InlineData("format", "simulator-reference-backtest")]
    [InlineData("schema_version", 2)]
    public void BacktestConfigLoaderRejectsUnsupportedFormatOrVersion(string field, object value)
    {
        var config = JsonNode.Parse(File.ReadAllText(MigratedConfigPath("ada")))!;
        config[field] = JsonValue.Create(value);
        var directory = Directory.CreateTempSubdirectory("simulator-config-");
        try
        {
            var path = Path.Combine(directory.FullName, "backtest.json");
            File.WriteAllText(path, config.ToJsonString());

            var error = Assert.Throws<InvalidDataException>(() => BacktestConfigLoader.Load(path));

            Assert.Contains(path, error.Message);
            Assert.Contains(field, error.Message);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string MigratedConfigPath(string name) =>
        Path.Combine(TestFixtures.DirectoryFor("ConfigMigration"), "dotnet", name + ".json");
}
